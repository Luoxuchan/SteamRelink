using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SteamRelink;

internal sealed class SettingsForm : Form
{
    private const int HeaderHeight = 56;
    private const int FooterHeight = 56;
    private const int BannerSlotHeight = 80;
    private const int BodyTop = HeaderHeight;
    private const int ContentHeight = 962;
    private const int ContentLogicalWidth = 486;
    private const int WmMouseWheel = 0x020A;
    private const int WhMouseLl = 14;
    private const int WsExComposited = 0x02000000;

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MsLlHookStruct
    {
        public NativePoint Pt;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr DwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(NativePoint point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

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
    private readonly System.Windows.Forms.Timer _scrollTimer = new() { Interval = 15 };
    private readonly Stopwatch _scrollClock = new();
    private double _scrollFraction;
    private double _scrollTarget;
    private IntPtr _mouseHook = IntPtr.Zero;
    private LowLevelMouseProc? _mouseHookProc;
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
    private readonly List<OverlayStyleOption> _overlayStyleOptions = new();
    private Label _lblHideTrayTitle = null!;
    private Label _lblHideTrayHint = null!;
    private readonly Label _lblIntegration = new();
    private readonly Button _btnIntegrationApply = new();
    private readonly Button _btnIntegrationRevert = new();

    private readonly BufferedPanel _integrationBannerHost = new();
    private readonly IntegrationBannerPanel _integrationBannerCard = new();
    private readonly Label _bannerTitle = new();
    private readonly Label _bannerSub = new();
    private readonly Button _bannerBtnEnable = new();
    private readonly Button _bannerBtnDismiss = new();
    private bool _bannerDismissedInSession;

    private readonly BufferedPanel _updateBannerHost = new();
    private readonly AccentBannerPanel _updateBannerCard = new();
    private readonly Label _updBannerTitle = new();
    private readonly Label _updBannerSub = new();
    private readonly Button _updBtnUpdate = new();
    private readonly Button _updBtnDismiss = new();

    private readonly List<Control> _bodyControls = new();
    private readonly Dictionary<Control, Rectangle> _baseBodyBounds = new();
    private readonly Action? _onRequestExitForUpdate;

    public SettingsForm(AppSettings settings, Action onChanged, Action? onRequestExitForUpdate = null)
    {
        _settings = settings;
        _onChanged = onChanged;
        _onRequestExitForUpdate = onRequestExitForUpdate;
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
        UpdateService.StateChanged += OnUpdateServiceStateChanged;
        RefreshIntegrationBanner(reposition: true);
        RefreshUpdateBanner(reposition: true);
        ApplyDpiScale(DeviceDpi / 96f);
        _scrollTimer.Tick += OnScrollTimerTick;
        RefreshScrollLayout();

        Shown += (_, _) =>
        {
            RefreshIntegrationStatus();
            RefreshIntegrationBanner(reposition: true);
            RefreshUpdateBanner(reposition: true);
            RefreshScrollLayout();
            UpdateService.RequestCheckOnSettingsOpen();
            Activate();
        };
    }

    protected override CreateParams CreateParams
    {
        get
        {
            // Composite all child controls into one offscreen surface so moving the window or
            // dragging the scrollbar quickly never smears / trails.
            var cp = base.CreateParams;
            cp.ExStyle |= WsExComposited;
            return cp;
        }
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

        // ---- in-content top banners (scroll with page): integration banner above, update banner below ----
        _integrationBannerHost.Location = new Point(0, 0);
        _integrationBannerHost.Size = new Size(ContentLogicalWidth, BannerSlotHeight);
        _integrationBannerHost.BackColor = BgDark;
        _integrationBannerHost.Visible = false;
        _integrationBannerHost.TabStop = false;

        _integrationBannerCard.Location = new Point(14, 3);
        _integrationBannerCard.Size = new Size(464, 74);
        _integrationBannerCard.TabStop = false;

        _bannerTitle.Text = "启用 Steam 启动集成服务";
        _bannerTitle.AutoSize = true;
        _bannerTitle.Location = new Point(14, 8);
        _bannerTitle.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
        _bannerTitle.ForeColor = Color.FromArgb(255, 246, 214);
        _bannerTitle.BackColor = Color.Transparent;

        _bannerSub.Text = "下次启动 SteamRelink 时无需重启 Steam";
        _bannerSub.AutoSize = true;
        _bannerSub.Location = new Point(14, 38);
        _bannerSub.Font = new Font("Microsoft YaHei UI", 8.5f);
        _bannerSub.ForeColor = Color.FromArgb(238, 228, 190);
        _bannerSub.BackColor = Color.Transparent;

        StyleSmallButton(_bannerBtnEnable, "启用", new Point(312, 23), new Size(62, 28));
        _bannerBtnEnable.BackColor = Color.FromArgb(232, 186, 48);
        _bannerBtnEnable.ForeColor = Color.FromArgb(28, 24, 10);
        _bannerBtnEnable.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
        _bannerBtnEnable.FlatAppearance.MouseOverBackColor = Color.FromArgb(246, 202, 70);
        _bannerBtnEnable.FlatAppearance.MouseDownBackColor = Color.FromArgb(214, 169, 35);
        _bannerBtnEnable.Click += OnBannerEnableClick;

        StyleSmallButton(_bannerBtnDismiss, "不再提醒", new Point(380, 23), new Size(72, 28));
        _bannerBtnDismiss.BackColor = Color.FromArgb(86, 76, 34);
        _bannerBtnDismiss.ForeColor = Color.FromArgb(252, 238, 188);
        _bannerBtnDismiss.Font = new Font("Microsoft YaHei UI", 8.5f);
        _bannerBtnDismiss.FlatAppearance.BorderSize = 1;
        _bannerBtnDismiss.FlatAppearance.BorderColor = Color.FromArgb(176, 145, 52);
        _bannerBtnDismiss.FlatAppearance.MouseOverBackColor = Color.FromArgb(104, 92, 42);
        _bannerBtnDismiss.FlatAppearance.MouseDownBackColor = Color.FromArgb(74, 65, 30);
        _bannerBtnDismiss.Click += OnBannerDismissClick;

        _integrationBannerCard.Controls.Add(_bannerTitle);
        _integrationBannerCard.Controls.Add(_bannerSub);
        _integrationBannerCard.Controls.Add(_bannerBtnEnable);
        _integrationBannerCard.Controls.Add(_bannerBtnDismiss);
        _integrationBannerHost.Controls.Add(_integrationBannerCard);
        _content.Controls.Add(_integrationBannerHost);

        // ---- update banner (directly below integration banner, also inside scroll content) ----
        _updateBannerHost.Location = new Point(0, BannerSlotHeight);
        _updateBannerHost.Size = new Size(ContentLogicalWidth, BannerSlotHeight);
        _updateBannerHost.BackColor = BgDark;
        _updateBannerHost.Visible = false;
        _updateBannerHost.TabStop = false;

        _updateBannerCard.Location = new Point(14, 3);
        _updateBannerCard.Size = new Size(464, 74);
        _updateBannerCard.TabStop = false;

        _updBannerTitle.AutoSize = false;
        _updBannerTitle.AutoEllipsis = true;
        _updBannerTitle.Text = "发现新版本";
        _updBannerTitle.Location = new Point(14, 8);
        _updBannerTitle.Size = new Size(240, 22);
        _updBannerTitle.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
        _updBannerTitle.ForeColor = Color.FromArgb(220, 239, 255);
        _updBannerTitle.BackColor = Color.Transparent;

        _updBannerSub.AutoSize = false;
        _updBannerSub.AutoEllipsis = true;
        _updBannerSub.Location = new Point(14, 38);
        _updBannerSub.Size = new Size(246, 22);
        _updBannerSub.Font = new Font("Microsoft YaHei UI", 8.5f);
        _updBannerSub.ForeColor = Color.FromArgb(196, 222, 240);
        _updBannerSub.BackColor = Color.Transparent;

        StyleSmallButton(_updBtnUpdate, UpdateService.UpdateButtonIdleText, new Point(266, 23), new Size(68, 28));
        _updBtnUpdate.BackColor = Accent;
        _updBtnUpdate.ForeColor = AccentInk;
        _updBtnUpdate.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
        _updBtnUpdate.FlatAppearance.MouseOverBackColor = Color.FromArgb(132, 206, 248);
        _updBtnUpdate.FlatAppearance.MouseDownBackColor = Color.FromArgb(84, 166, 214);
        _updBtnUpdate.Click += OnUpdateButtonClickAsync;

        StyleSmallButton(_updBtnDismiss, "不再提醒此版本", new Point(342, 23), new Size(108, 28));
        _updBtnDismiss.BackColor = Color.FromArgb(38, 67, 90);
        _updBtnDismiss.ForeColor = Color.FromArgb(206, 229, 245);
        _updBtnDismiss.Font = new Font("Microsoft YaHei UI", 8.5f);
        _updBtnDismiss.FlatAppearance.BorderSize = 1;
        _updBtnDismiss.FlatAppearance.BorderColor = Color.FromArgb(88, 138, 172);
        _updBtnDismiss.FlatAppearance.MouseOverBackColor = Color.FromArgb(52, 88, 116);
        _updBtnDismiss.FlatAppearance.MouseDownBackColor = Color.FromArgb(30, 54, 74);
        _updBtnDismiss.Click += OnUpdateDismissClick;

        _updateBannerCard.Controls.Add(_updBannerTitle);
        _updateBannerCard.Controls.Add(_updBannerSub);
        _updateBannerCard.Controls.Add(_updBtnUpdate);
        _updateBannerCard.Controls.Add(_updBtnDismiss);
        _updateBannerHost.Controls.Add(_updateBannerCard);
        _content.Controls.Add(_updateBannerHost);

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

        // ---- 悬浮窗图标风格（主界面与好友界面共用） ----
        AddRowLabel("悬浮窗图标风格", 395);
        var overlayStyleItems = new (OverlayIconStyle Style, string Label)[]
        {
            (OverlayIconStyle.Yagi, "八木天线"),
            (OverlayIconStyle.Lightning, "闪电"),
            (OverlayIconStyle.Refresh, "刷新按钮"),
        };
        for (var i = 0; i < overlayStyleItems.Length; i++)
        {
            var option = new OverlayStyleOption(overlayStyleItems[i].Style, overlayStyleItems[i].Label)
            {
                Location = new Point(22 + i * 155, Y(417)),
                Size = new Size(146, 70),
            };
            option.Click += OnOverlayIconStyleClick;
            _overlayStyleOptions.Add(option);
            AddBody(option);
        }
        AddHint("默认八木天线；主界面与好友界面共用同一图标风格，点击即保存。", 493);
        AddBody(CreateSeparator(517));

        _lblHideTrayTitle = AddRowLabel("隐藏托盘图标", 527);
        _lblHideTrayHint = AddSubLabel("开启后隐藏托盘图标；仍可通过悬浮窗右键菜单打开设置", 545);
        StyleToggle(_tgHideTray, 432, Y(530));
        _tgHideTray.CheckedChanged += OnHideTrayChanged;
        AddBody(_tgHideTray);
        AddBody(CreateSeparator(571));

        // ---- 托盘图标风格 ----
        AddBody(CreateSectionLabel("托盘图标风格", 579));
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
                Location = new Point(22 + i * 116, Y(601)),
                Size = new Size(108, 70),
            };
            option.Click += OnTrayIconStyleClick;
            _iconStyleOptions.Add(option);
            AddBody(option);
        }
        AddHint("圆形 Steam 风格：经典（八木天线）/ 极简（闪电）/ 霓虹（链环）/ 信号（电波）", 677);
        AddBody(CreateSeparator(703));

        // ---- 通知 ----
        AddBody(CreateSectionLabel("通知", 711));

        AddRowLabel("总通知", 733);
        AddSubLabel("关闭后不再弹出任何系统通知（不影响日志与悬浮窗）", 751);
        StyleToggle(_tgNotifyMaster, 432, Y(736));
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
            var top = Y(773 + i * 26);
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

        AddBody(CreateSeparator(911));

        // ---- Steam 启动集成（合并单行标题与状态，去掉“（可选）”重复语义）----
        _lblIntegration.AutoSize = false;
        _lblIntegration.AutoEllipsis = true;
        _lblIntegration.TextAlign = ContentAlignment.MiddleLeft;
        _lblIntegration.Location = new Point(22, Y(934));
        _lblIntegration.Size = new Size(266, 26);
        _lblIntegration.ForeColor = TextDim;
        _lblIntegration.Font = new Font("Microsoft YaHei UI", 9f);
        _lblIntegration.Text = "Steam 启动集成：检测中…";
        AddBody(_lblIntegration);

        StyleSmallButton(_btnIntegrationApply, "启用…", new Point(296, Y(934)), new Size(86, 26));
        _btnIntegrationApply.Click += OnIntegrationApplyClick;
        AddBody(_btnIntegrationApply);

        StyleSmallButton(_btnIntegrationRevert, "撤销", new Point(390, Y(934)), new Size(86, 26));
        _btnIntegrationRevert.Click += OnIntegrationRevertClick;
        AddBody(_btnIntegrationRevert);

        AddHint("让 Steam 启动时带上 -cef-enable-debugging（修改启动项与快捷方式）", 962);
        AddHint("启动 SteamRelink 时无需重启 Steam", 981);

        // Capture base logical positions of scrollable settings controls (excluding top banners).
        // Banner offsets are always derived from this snapshot, so repeated show/hide never drifts.
        foreach (Control c in _content.Controls)
        {
            if (ReferenceEquals(c, _integrationBannerHost) || ReferenceEquals(c, _updateBannerHost))
                continue;
            _bodyControls.Add(c);
            _baseBodyBounds[c] = c.Bounds;
        }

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
        {
            _scrollFraction = 0;
            _scrollTarget = 0;
            _scrollTimer.Stop();
        }
        var offset = (int)Math.Round(_scrollFraction * maxScroll);
        var targetTop = -offset;
        if (_content.Top != targetTop)
        {
            _content.Top = targetTop;
            // Repaint the whole viewport so fast wheel / scrollbar drags never leave trails.
            _viewport.Invalidate();
        }
        _scrollBar.UpdateMetrics(_viewport.Height, _content.Height, _scrollFraction);
        _scrollBar.Visible = maxScroll > 0;
    }

    private void ScrollToFraction(double fraction)
    {
        // Direct manipulation (dragging the slim scrollbar) stops any wheel glide in progress.
        _scrollTimer.Stop();
        _scrollFraction = Math.Clamp(fraction, 0.0, 1.0);
        _scrollTarget = _scrollFraction;
        RefreshScrollLayout();
    }

    private void ScrollByWheelDelta(int delta)
    {
        var maxScroll = _content.Height - _viewport.Height;
        if (maxScroll <= 0)
            return;
        var notches = delta / 120.0;
        var step = _viewport.Height * 0.16 / maxScroll;
        _scrollTarget = Math.Clamp(_scrollTarget - notches * step, 0.0, 1.0);
        if (!_scrollTimer.Enabled)
        {
            _scrollClock.Restart();
            _scrollTimer.Start();
        }
    }

    private void OnScrollTimerTick(object? sender, EventArgs e)
    {
        var dt = Math.Clamp(_scrollClock.Elapsed.TotalSeconds, 0.001, 0.05);
        _scrollClock.Restart();
        var diff = _scrollTarget - _scrollFraction;
        if (Math.Abs(diff) < 0.0005)
        {
            _scrollFraction = _scrollTarget;
            _scrollTimer.Stop();
        }
        else
        {
            // Exponential ease-out: glides smoothly to the accumulated wheel target (~55 ms time constant).
            var alpha = 1.0 - Math.Exp(-dt / 0.055);
            _scrollFraction += diff * alpha;
        }
        RefreshScrollLayout();
    }

    private void InstallMouseWheelHook()
    {
        if (_mouseHook != IntPtr.Zero)
            return;
        _mouseHookProc = MouseWheelHookProc;
        try
        {
            _mouseHook = SetWindowsHookEx(WhMouseLl, _mouseHookProc, GetModuleHandle(null), 0);
            if (_mouseHook == IntPtr.Zero)
                AppLog.Warn($"安装鼠标滚轮钩子失败：Win32 {Marshal.GetLastWin32Error()}");
        }
        catch (Exception ex)
        {
            _mouseHook = IntPtr.Zero;
            _mouseHookProc = null;
            AppLog.Warn("安装鼠标滚轮钩子异常：" + ex.Message);
        }
    }

    private void UninstallMouseWheelHook()
    {
        if (_mouseHook == IntPtr.Zero)
            return;
        try
        {
            UnhookWindowsHookEx(_mouseHook);
        }
        catch
        {
            // Ignore cleanup failures during exit.
        }
        _mouseHook = IntPtr.Zero;
        _mouseHookProc = null;
    }

    private IntPtr MouseWheelHookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (nCode >= 0 && wParam == (IntPtr)WmMouseWheel && !IsDisposed && IsHandleCreated && Visible && Enabled && _scrollBar.Visible)
            {
                var info = Marshal.PtrToStructure<MsLlHookStruct>(lParam);
                var cursor = new Point(info.Pt.X, info.Pt.Y);
                // A low-level mouse hook receives the wheel even when another app is in the
                // foreground, so the settings window scrolls whenever the cursor is over it.
                // Only do so while our own window is actually visible at the cursor: if another
                // window (or one of its children) covers that point, let the wheel pass through
                // to that window instead of scrolling the settings page underneath it.
                var hit = WindowFromPoint(info.Pt);
                var root = hit == IntPtr.Zero ? IntPtr.Zero : GetAncestor(hit, 2); // GA_ROOT
                if (root == Handle && _viewport.RectangleToScreen(_viewport.ClientRectangle).Contains(cursor))
                {
                    var delta = unchecked((short)((info.MouseData >> 16) & 0xFFFF));
                    if (delta != 0)
                    {
                        ScrollByWheelDelta(delta);
                        return (IntPtr)1;
                    }
                }
            }
        }
        catch
        {
            // Never let an exception escape into the Win32 hook chain.
        }
        return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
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
        InstallMouseWheelHook();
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
        _scrollTimer.Stop();
        UninstallMouseWheelHook();
        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            UninstallMouseWheelHook();
            UpdateService.StateChanged -= OnUpdateServiceStateChanged;
        }
        base.Dispose(disposing);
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
        // Every time the settings page is opened, show the yellow banner again if integration is not enabled
        // (independent of the persistent "不再提醒" flag, which suppresses the startup toast notification).
        _bannerDismissedInSession = false;
        RefreshFromSystem();
        RefreshIntegrationBanner(reposition: true);
        RefreshUpdateBanner(reposition: true);
        UpdateService.RequestCheckOnSettingsOpen();
        _scrollTimer.Stop();
        _scrollFraction = 0;
        _scrollTarget = 0;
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

        foreach (var option in _overlayStyleOptions)
            option.Selected = option.Style == _settings.OverlayIconStyle;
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

    private void OnOverlayIconStyleClick(object? sender, EventArgs e)
    {
        if (sender is not OverlayStyleOption option || _settings.OverlayIconStyle == option.Style)
            return;
        _settings.OverlayIconStyle = option.Style;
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
                _lblIntegration.Text = "Steam 启动集成：已启用";
                _lblIntegration.ForeColor = Green;
            }
            else if (status.AnyConfigured)
            {
                _lblIntegration.Text = $"Steam 启动集成：部分启用（{status.Summary}）";
                _lblIntegration.ForeColor = Amber;
            }
            else
            {
                _lblIntegration.Text = "Steam 启动集成：未启用";
                _lblIntegration.ForeColor = TextDim;
            }
            _btnIntegrationApply.Enabled = !status.FullyConfigured;
            _btnIntegrationRevert.Enabled = status.AnyConfigured;
        }
        catch (Exception ex)
        {
            _lblIntegration.Text = "Steam 启动集成：检测失败";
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
        RefreshIntegrationBanner(reposition: true);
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
        // Explicitly reverting integration brings back both the yellow banner and startup reminder toast.
        _bannerDismissedInSession = false;
        _settings.DismissIntegrationBanner = false;
        try { _settings.Save(); } catch { }
        foreach (var line in report.Lines)
            AppLog.Info("启动集成：" + line);
        MessageBox.Show(this, report.Ok ? "已撤销 Steam 启动集成。" : "部分项目未能还原：\n" + string.Join("\n", report.Lines),
            "撤销 Steam 启动集成", MessageBoxButtons.OK, report.Ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        RefreshIntegrationStatus();
        RefreshIntegrationBanner(reposition: true);
    }

    // ---------- top integration banner ----------

    private bool ShouldShowIntegrationBanner()
    {
        if (_bannerDismissedInSession)
            return false;
        try
        {
            return !StartupIntegration.GetStatus().FullyConfigured;
        }
        catch (Exception ex)
        {
            AppLog.Warn("检查启动集成横幅显示条件失败：" + ex.Message);
            return false;
        }
    }

    private void RefreshIntegrationBanner(bool reposition = true)
    {
        SetIntegrationBannerVisible(ShouldShowIntegrationBanner(), reposition);
    }

    private void SetIntegrationBannerVisible(bool show, bool reposition = true)
    {
        _integrationBannerHost.Visible = show;
        ApplyBannerLayout();
        _integrationBannerHost.Invalidate(true);
    }

    /// <summary>
    /// Stacks integration banner at content top (y=0), update banner directly below it, shifts
    /// settings body controls by the visible banner slots and grows content height accordingly.
    /// Viewport and scrollbar stay fixed at full body height (both banners scroll with content).
    /// </summary>
    private void ApplyBannerLayout()
    {
        int integH = _integrationBannerHost.Visible ? BannerSlotHeight : 0;
        int updH = _updateBannerHost.Visible ? BannerSlotHeight : 0;
        int bodyOffset = integH + updH;
        int vpLogicalHeight = _baseClientSize.Height - HeaderHeight - FooterHeight;
        float scale = _currentScale > 0 ? _currentScale : 1f;

        ApplyLogicalRect(_integrationBannerHost, new Rectangle(0, 0, ContentLogicalWidth, BannerSlotHeight), scale);
        ApplyLogicalRect(_updateBannerHost, new Rectangle(0, integH, ContentLogicalWidth, BannerSlotHeight), scale);

        foreach (var ctrl in _bodyControls)
        {
            if (!_baseBodyBounds.TryGetValue(ctrl, out var b))
                continue;
            ApplyLogicalRect(ctrl, new Rectangle(b.X, b.Y + bodyOffset, b.Width, b.Height), scale);
        }

        ApplyLogicalRect(_content, new Rectangle(0, 0, ContentLogicalWidth, ContentHeight + bodyOffset), scale);
        ApplyLogicalRect(_viewport, new Rectangle(0, HeaderHeight, ContentLogicalWidth, vpLogicalHeight), scale);
        ApplyLogicalRect(_scrollBar, new Rectangle(ContentLogicalWidth, HeaderHeight + 4, 10, Math.Max(40, vpLogicalHeight - 8)), scale);

        _scrollFraction = Math.Clamp(_scrollFraction, 0.0, 1.0);
        _scrollTarget = Math.Clamp(_scrollTarget, 0.0, 1.0);
        RefreshScrollLayout();
        _viewport.Invalidate();
        _content.Invalidate(true);
    }

    // ---------- update banner --------------------

    public void RefreshUpdateBanner() => RefreshUpdateBanner(reposition: true);

    private void RefreshUpdateBanner(bool reposition = true) =>
        SetUpdateBannerVisible(UpdateService.ShouldShowBanner(_settings));

    private void SetUpdateBannerVisible(bool show)
    {
        _updateBannerHost.Visible = show;
        if (show)
        {
            string tag = UpdateService.LatestTag;
            _updBannerTitle.Text = UpdateService.State == UpdateCheckState.Downloading
                ? $"正在更新到 {tag}"
                : $"发现新版本 {tag}";

            if (UpdateService.State == UpdateCheckState.Downloading)
            {
                _updBannerSub.Text = "正在下载更新包并校验，完成后将自动重启…";
                _updBannerSub.ForeColor = Color.FromArgb(196, 222, 240);
                _updBtnUpdate.Text = UpdateService.UpdateButtonIdleText;
                _updBtnUpdate.Enabled = false;
                _updBtnDismiss.Enabled = false;
            }
            else if (UpdateService.State == UpdateCheckState.Failed)
            {
                _updBannerSub.Text = UpdateService.FailureSubText;
                _updBannerSub.ForeColor = Color.FromArgb(248, 196, 110);
                _updBtnUpdate.Text = UpdateService.UpdateButtonManualText;
                _updBtnUpdate.Enabled = true;
                _updBtnDismiss.Enabled = true;
            }
            else
            {
                _updBannerSub.Text = "点击一键更新自动下载并重启 SteamRelink";
                _updBannerSub.ForeColor = Color.FromArgb(196, 222, 240);
                _updBtnUpdate.Text = UpdateService.UpdateButtonIdleText;
                _updBtnUpdate.Enabled = true;
                _updBtnDismiss.Enabled = true;
            }
        }

        ApplyBannerLayout();
        _updateBannerHost.Invalidate(true);
    }

    private void OnUpdateServiceStateChanged()
    {
        if (IsDisposed)
            return;
        try
        {
            if (InvokeRequired)
                BeginInvoke(() => { if (!IsDisposed) RefreshUpdateBanner(); });
            else
                RefreshUpdateBanner();
        }
        catch
        {
            // Ignore handle/teardown races.
        }
    }

    private async void OnUpdateButtonClickAsync(object? sender, EventArgs e)
    {
        // Failure state: [手动更新] opens the latest release page in browser.
        if (UpdateService.State == UpdateCheckState.Failed)
        {
            UpdateService.OpenManualDownloadPage();
            return;
        }
        if (UpdateService.State == UpdateCheckState.Downloading)
            return;

        _updBtnUpdate.Enabled = false;
        try
        {
            bool startedOrOk = await UpdateService.DownloadAndApplyAsync(() =>
            {
                try
                {
                    if (IsDisposed) return;
                    if (InvokeRequired) BeginInvoke(() => _onRequestExitForUpdate?.Invoke());
                    else _onRequestExitForUpdate?.Invoke();
                }
                catch (Exception ex) { AppLog.Warn("自更新请求退出异常：" + ex.Message); }
            });
            AppLog.Info("一键更新触发结果：startedOrOk=" + startedOrOk + " 当前状态=" + UpdateService.State);
        }
        catch (Exception ex)
        {
            AppLog.Error("一键更新按钮处理异常：" + ex.Message);
        }
        finally
        {
            if (!IsDisposed && UpdateService.State != UpdateCheckState.Downloading)
                RefreshUpdateBanner();
        }
    }

    private void OnUpdateDismissClick(object? sender, EventArgs e)
    {
        string dismissedTag = UpdateService.LatestTag;
        if (string.IsNullOrWhiteSpace(dismissedTag))
            return;
        _settings.DismissedUpdateVersion = dismissedTag;
        _settings.Save();
        AppLog.Info($"用户点击更新横幅“不再提醒此版本”：{dismissedTag}（不影响未来新版本提醒）");
        SetUpdateBannerVisible(false);
    }

    private void ApplyLogicalRect(Control control, Rectangle logical, float scale)
    {
        _logicalBounds[control] = logical;
        control.Bounds = new Rectangle(
            (int)Math.Round(logical.X * scale),
            (int)Math.Round(logical.Y * scale),
            (int)Math.Round(logical.Width * scale),
            (int)Math.Round(logical.Height * scale));
    }

    private void OnBannerEnableClick(object? sender, EventArgs e)
    {
        // No secondary confirmation: apply directly, then hide banner when enabled.
        _bannerBtnEnable.Enabled = false;
        try
        {
            var report = StartupIntegration.Apply();
            foreach (var line in report.Lines)
                AppLog.Info("顶部横幅启用启动集成：" + line);

            bool enabledNow;
            try { enabledNow = report.Ok && StartupIntegration.GetStatus().FullyConfigured; }
            catch { enabledNow = report.Ok; }

            RefreshIntegrationStatus();
            SetIntegrationBannerVisible(!enabledNow && ShouldShowIntegrationBanner(), reposition: true);

            if (enabledNow)
            {
                ToastNotifier.Show("已启用 Steam 启动集成", "下次启动 Steam 会自动携带调试参数，重启 SteamRelink 无需重启 Steam。", _settings.TrayIconStyle, IconFactory.StateGreen);
            }
            else
            {
                MessageBox.Show(this, string.Join("\n", report.Lines), "部分项目未能启用", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("横幅启用启动集成失败：" + ex.Message);
            MessageBox.Show(this, "启用失败：" + ex.Message, "SteamRelink", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _bannerBtnEnable.Enabled = true;
        }
    }

    private void OnBannerDismissClick(object? sender, EventArgs e)
    {
        _bannerDismissedInSession = true;
        _settings.DismissIntegrationBanner = true; // suppresses startup integration reminder toast
        _settings.Save();
        AppLog.Info("用户点击启动集成横幅“不再提醒”：本次隐藏黄色横幅并关闭启动提醒通知（下次打开设置若仍未启用仍会显示横幅）");
        SetIntegrationBannerVisible(false, reposition: true);
        try { _onChanged?.Invoke(); } catch (Exception ex) { AppLog.Warn("设置变更回调异常：" + ex.Message); }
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

    private sealed class AccentBannerPanel : Panel
    {
        private static readonly Color BaseColor = Color.FromArgb(27, 40, 56);

        public AccentBannerPanel()
        {
            DoubleBuffered = true;
            BackColor = BaseColor;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var baseBrush = new SolidBrush(BaseColor))
                g.FillRectangle(baseBrush, 0, 0, Width, Height);
            using (var fill = new SolidBrush(Color.FromArgb(34, 102, 192, 244)))
                g.FillRectangle(fill, 0, 0, Width, Height);
            using (var borderPen = new Pen(Color.FromArgb(88, 166, 220), 1.5f))
                g.DrawRectangle(borderPen, 1, 1, Width - 3, Height - 3);
        }
    }

    private sealed class IntegrationBannerPanel : Panel
    {
        private static readonly Color BaseColor = Color.FromArgb(27, 40, 56);

        public IntegrationBannerPanel()
        {
            DoubleBuffered = true;
            BackColor = BaseColor;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var baseBrush = new SolidBrush(BaseColor))
                g.FillRectangle(baseBrush, 0, 0, Width, Height);
            // Semi-transparent yellow tint (~17% alpha) layered over the dark background.
            using (var yellowFill = new SolidBrush(Color.FromArgb(44, 245, 198, 55)))
                g.FillRectangle(yellowFill, 0, 0, Width, Height);
            using (var borderPen = new Pen(Color.FromArgb(236, 188, 44), 1.5f))
                g.DrawRectangle(borderPen, 1, 1, Width - 3, Height - 3);
        }
    }
}