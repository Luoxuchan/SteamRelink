using System.Runtime.InteropServices;

namespace SteamRelink;

internal sealed class TrayAppContext : ApplicationContext
{
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr SetFocus(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hWnd);
    private readonly NotifyIcon _tray;
    private readonly ContextMenuStrip _menu;
    private readonly AppSettings _settings;
    private readonly LocalCallbackServer _callback;
    private readonly SteamMonitorService _service;
    private readonly SettingsForm _settingsForm;
    private readonly Control _invoker = new();
    private readonly System.Windows.Forms.Timer _startupTimer;
    private readonly EventWaitHandle _showEvent;

    private Icon? _trayIcon;
    private Color _trayIconColor = Color.Empty;
    private TrayIconStyle _trayIconStyle = (TrayIconStyle)(-1);
    private MonitorSnapshot _snapshot = new();
    private bool _steamBusy;
    private bool _exited;

    public TrayAppContext(int port, bool startInTray, EventWaitHandle showEvent)
    {
        _showEvent = showEvent;
        _ = _invoker.Handle; // Force handle creation so background events can marshal to the UI thread.

        _settings = AppSettings.Load();
        _ = Task.Run(AutoStartManager.MigrateLegacyRunToTaskIfNeeded);
        _callback = new LocalCallbackServer();
        _callback.MenuRequested += () => Post(ShowContextMenuAtCursor);
        _service = new SteamMonitorService(port, _settings, _callback);
        _settingsForm = new SettingsForm(_settings, OnSettingsChanged, () => Post(() => ExitApp()));
        UpdateService.StateChanged += () => Post(() =>
        {
            if (!_settingsForm.IsDisposed)
                _settingsForm.RefreshUpdateBanner();
        });
        UpdateService.StartBackgroundChecks();

        _menu = new ContextMenuStrip();
        _menu.Opening += (_, _) => RebuildMenu();

        _tray = new NotifyIcon
        {
            Visible = false,
            ContextMenuStrip = _menu,
            Text = "SteamRelink · 正在检测 Steam 状态…",
        };
        SetTrayIcon(IconFactory.StateGray, "SteamRelink · 正在检测 Steam 状态…");
        ApplyTrayVisibility();
        _tray.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                ShowSettingsWindow();
        };

        _service.SnapshotChanged += snapshot => Post(() => ApplySnapshot(snapshot));
        _service.NotificationRequested += (title, message, icon) => Post(() => ShowBalloon(title, message, icon));

        _service.Start();

        _startupTimer = new System.Windows.Forms.Timer { Interval = 350 };
        _startupTimer.Tick += async (_, _) =>
        {
            _startupTimer.Stop();
            await RunStartupFlowAsync();
        };
        _startupTimer.Start();
        ProcessGuardian.StartForMainProcess(port);

        // Watch for a second instance asking us to surface the settings window.
        var watcher = new Thread(WatchShowEvent) { IsBackground = true, Name = "SteamRelinkShowWatcher" };
        watcher.Start();
    }

    // ---------- cross-thread helpers ----------

    private void Post(Action action)
    {
        if (_exited || _invoker.IsDisposed)
            return;
        try
        {
            if (_invoker.InvokeRequired)
                _invoker.BeginInvoke(action);
            else
                action();
        }
        catch
        {
            // Ignore shutdown races.
        }
    }

    private void WatchShowEvent()
    {
        while (!_exited)
        {
            bool signaled;
            try
            {
                signaled = _showEvent.WaitOne(300);
            }
            catch
            {
                return;
            }
            if (signaled && !_exited)
                Post(ShowSettingsWindow);
        }
    }

    private void OnSettingsChanged()
    {
        try { _service.OnSettingsChanged(); } catch { }
        ApplyTrayVisibility();
        ApplySnapshot(_service.CurrentSnapshot);
    }

    private void ApplyTrayVisibility()
    {
        var shouldShow = !_settings.HideTrayIcon;
        try
        {
            if (_tray.Visible != shouldShow)
                _tray.Visible = shouldShow;
        }
        catch
        {
            // Tray errors must never crash the background service.
        }
    }

    private void ShowSettingsWindow()
    {
        if (_exited || _settingsForm.IsDisposed)
            return;
        _settingsForm.ShowSettings();
    }

    // ---------- tray icon / notifications ----------

    private static Color StateColor(SteamLinkState state) => state switch
    {
        SteamLinkState.Connected => IconFactory.StateGreen,
        SteamLinkState.Disconnected or SteamLinkState.Reconnecting => IconFactory.StateAmber,
        SteamLinkState.DebugDisabled => IconFactory.StateRed,
        _ => IconFactory.StateGray,
    };

    private void SetTrayIcon(Color color, string tooltip, TrayIconStyle? styleOverride = null)
    {
        try
        {
            var style = styleOverride ?? _settings.TrayIconStyle;
            if (color != _trayIconColor || style != _trayIconStyle || _trayIcon is null)
            {
                var newIcon = IconFactory.CreateIcon(32, color, style);
                var oldIcon = _trayIcon;
                _trayIcon = newIcon;
                _trayIconColor = color;
                _trayIconStyle = style;
                _tray.Icon = newIcon;
                oldIcon?.Dispose();
            }
            _tray.Text = tooltip.Length > 60 ? tooltip[..60] : tooltip;
        }
        catch
        {
            // Tray errors must never crash the background service.
        }
    }

    private void ApplySnapshot(MonitorSnapshot snapshot)
    {
        if (_exited)
            return;
        _snapshot = snapshot;
        var color = StateColor(snapshot.State);
        var tooltip = snapshot.State switch
        {
            SteamLinkState.Connected => "SteamRelink · Steam 已连接（在线）",
            SteamLinkState.Disconnected => "SteamRelink · Steam 已断连",
            SteamLinkState.Reconnecting => "SteamRelink · Steam 已断连，正在回连…",
            SteamLinkState.DebugDisabled => "SteamRelink · 需要重启 Steam 以启用回连",
            SteamLinkState.NotRunning => "SteamRelink · Steam 未运行",
            SteamLinkState.Waiting => "SteamRelink · 正在等待 Steam 就绪…",
            _ => "SteamRelink · 正在检测 Steam 状态…",
        };
        SetTrayIcon(color, tooltip, _settings.TrayIconStyle);
    }

    private void ShowBalloon(string title, string message, ToolTipIcon icon)
    {
        if (_exited)
            return;
        try
        {
            // Use our own icon-accurate toast (draws the user's selected tray icon style directly,
            // bypassing Windows' cached old exe icon) and still notify when the tray icon is hidden.
            var barColor = icon switch
            {
                ToolTipIcon.Error => IconFactory.StateRed,
                ToolTipIcon.Warning => IconFactory.StateAmber,
                _ => IconFactory.SteamBlue,
            };
            ToastNotifier.Show(title, message, _settings.TrayIconStyle, barColor);
        }
        catch
        {
            // Ignore notification failures.
        }
    }

    // ---------- tray context menu ----------

    private void RebuildMenu()
    {
        _menu.Items.Clear();
        var snap = _service.CurrentSnapshot;
        _snapshot = snap;
        var bold = new Font(_menu.Font, FontStyle.Bold);

        var header = new ToolStripMenuItem("● " + snap.StateText) { Enabled = false, Font = bold };
        var autoItem = new ToolStripMenuItem("自动回连：" + snap.AutoStatusText) { Enabled = false };
        var overlayItem = new ToolStripMenuItem("悬浮窗：" + snap.OverlayStatusText) { Enabled = false };
        var lastItem = new ToolStripMenuItem("上次：" + (string.IsNullOrWhiteSpace(snap.LastReconnectText) ? "无" : snap.LastReconnectText)) { Enabled = false };

        var reconnectItem = new ToolStripMenuItem("立即重连")
        {
            Enabled = !_steamBusy && !_exited && snap.DebugReady,
            Font = bold,
        };
        reconnectItem.Click += (_, _) => _service.TriggerManualReconnect("托盘菜单");

        _menu.Items.Add(header);
        _menu.Items.Add(autoItem);
        _menu.Items.Add(overlayItem);
        _menu.Items.Add(lastItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(reconnectItem);

        if (snap.State == SteamLinkState.DebugDisabled)
        {
            var restartItem = new ToolStripMenuItem("重启 Steam…")
            {
                Enabled = !_steamBusy && !_exited,
                Font = bold,
            };
            restartItem.Click += OnRestartSteamMenuClick;
            _menu.Items.Add(restartItem);
        }
        else if (snap.State == SteamLinkState.NotRunning)
        {
            var startItem = new ToolStripMenuItem("启动 Steam…")
            {
                Enabled = !_steamBusy && !_exited,
                Font = bold,
            };
            startItem.Click += OnStartSteamMenuClick;
            _menu.Items.Add(startItem);
        }

        _menu.Items.Add(new ToolStripSeparator());

        var settingsItem = new ToolStripMenuItem("设置…");
        settingsItem.Click += (_, _) => ShowSettingsWindow();

        var logItem = new ToolStripMenuItem("运行日志");
        logItem.Click += (_, _) => OpenLog();

        var exitItem = new ToolStripMenuItem("退出");
        exitItem.Click += (_, _) => ExitApp();

        var versionItem = new ToolStripMenuItem("构建版本 " + BuildInfo.BuildNumber) { Enabled = false };

        _menu.Items.Add(settingsItem);
        _menu.Items.Add(logItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(versionItem);
        _menu.Items.Add(exitItem);
    }

    /// <summary>Shows the exact same menu as the tray icon, anchored at the cursor (called from Steam overlay right-click).</summary>
    private void ShowContextMenuAtCursor()
    {
        if (_exited)
            return;
        try
        {
            RebuildMenu();
            _menu.Show(Cursor.Position);

            // The overlay right-click arrives from Steam's process, so our process is still in the
            // background here. Force the drop-down to the foreground; otherwise Windows leaves
            // keyboard/mouse input with Steam and the menu disappears without handling clicks.
            var menuHandle = _menu.Handle;
            if (menuHandle != IntPtr.Zero)
                ForceForeground(menuHandle);
            try { _menu.Capture = true; } catch { }
        }
        catch (Exception ex)
        {
            AppLog.Warn("显示悬浮窗右键菜单失败：" + ex.Message);
        }
    }

    private static void ForceForeground(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero)
            return;
        var foreground = GetForegroundWindow();
        if (foreground == hWnd)
            return;

        var currentThread = GetCurrentThreadId();
        var foregroundThread = foreground == IntPtr.Zero ? 0 : GetWindowThreadProcessId(foreground, out _);
        var attached = false;
        try
        {
            if (foregroundThread != 0 && foregroundThread != currentThread)
                attached = AttachThreadInput(currentThread, foregroundThread, true);
            BringWindowToTop(hWnd);
            SetForegroundWindow(hWnd);
            SetFocus(hWnd);
        }
        finally
        {
            if (attached)
                AttachThreadInput(currentThread, foregroundThread, false);
        }
    }

    private async void OnRestartSteamMenuClick(object? sender, EventArgs e)
    {
        if (_steamBusy || _exited)
            return;
        var answer = MessageBox.Show(
            "将重启 Steam 并启用本地重连端口。\n\n重启 Steam 会中断正在运行的游戏，是否继续？",
            "SteamRelink · 重启 Steam",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes)
            return;

        _steamBusy = true;
        try
        {
            var (ok, message) = await _service.RestartSteamWithDebugAsync();
            if (!ok)
                MessageBox.Show(message, "SteamRelink", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _steamBusy = false;
        }
    }

    private async void OnStartSteamMenuClick(object? sender, EventArgs e)
    {
        if (_steamBusy || _exited)
            return;
        _steamBusy = true;
        try
        {
            var (ok, message) = await _service.StartSteamWithDebugAsync();
            if (!ok)
                MessageBox.Show(message, "SteamRelink", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _steamBusy = false;
        }
    }

    // ---------- startup confirmation flow ----------

    private async Task RunStartupFlowAsync()
    {
        if (_exited)
            return;

        var deadline = DateTime.UtcNow.AddSeconds(16);
        MonitorSnapshot snap = _service.CurrentSnapshot;
        while (DateTime.UtcNow < deadline && !_exited)
        {
            snap = _service.CurrentSnapshot;
            if (snap.State is not (SteamLinkState.Unknown or SteamLinkState.Waiting))
                break;
            await Task.Delay(250);
        }

        snap = _service.CurrentSnapshot;
        if (!_exited)
        {
            if (snap.State == SteamLinkState.DebugDisabled)
                await PromptRestartSteamAsync();
            else if (snap.State == SteamLinkState.NotRunning)
                await PromptStartSteamAsync();
            else if (snap.State == SteamLinkState.Waiting && DateTime.UtcNow >= deadline && !SteamDiscovery.IsSteamRunning())
                await PromptStartSteamAsync();
        }

        _service.RaiseStartupNotification();
        ShowStartupIntegrationHintIfNeeded();
        ShowSelfUpdateErrorIfAny();
    }

    private void ShowStartupIntegrationHintIfNeeded()
    {
        try
        {
            if (_exited || _settings.DismissIntegrationBanner || !_settings.NotificationsEnabled)
                return;
            if (StartupIntegration.GetStatus().FullyConfigured)
                return;

            // Yellow theme (instead of blue) + click directly opens the settings page.
            var yellow = Color.FromArgb(248, 205, 45);
            ToastNotifier.Show(
                "Steam 启动集成未启用",
                "点击此处打开设置页启用，下次启动 SteamRelink 无需重启 Steam",
                _settings.TrayIconStyle,
                yellow,
                onClick: () => Post(ShowSettingsWindow),
                iconAccent: yellow);
            AppLog.Info("启动集成未启用：已弹出黄色启动提醒通知（点击卡片打开设置页）");
        }
        catch (Exception ex)
        {
            AppLog.Warn("启动集成提醒检查失败：" + ex.Message);
        }
    }

    private void ShowSelfUpdateErrorIfAny()
    {
        try
        {
            string errFile = Path.Combine(AppLog.LogDirectory, "update-replace-error.txt");
            if (!File.Exists(errFile))
                return;
            string detail = File.ReadAllText(errFile).Trim();
            File.Delete(errFile);
            AppLog.Warn("上次一键更新文件替换未成功：" + detail);
            ToastNotifier.Show(
                "自动更新未能完成替换",
                "已保留当前版本并正常启动。点击此处手动下载最新版更新。",
                _settings.TrayIconStyle,
                Color.FromArgb(229, 165, 10),
                onClick: () => Post(UpdateService.OpenManualDownloadPage),
                iconAccent: Color.FromArgb(229, 165, 10));
        }
        catch (Exception ex)
        {
            AppLog.Warn("读取自更新错误标记失败：" + ex.Message);
        }
    }

    private async Task PromptRestartSteamAsync()
    {
        var answer = MessageBox.Show(
            "检测到 Steam 正在运行，但尚未启用本地重连端口。\n\n" +
            "SteamRelink 需要重启一次 Steam，并带上 -cef-enable-debugging 启动参数，之后才能在不重启 Steam 的情况下回连并显示悬浮窗。\n\n" +
            "重启 Steam 会中断正在运行的游戏。是否现在重启 Steam？",
            "SteamRelink · 需要重启 Steam",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2);
        AppLog.Info("启动提示：需要重启 Steam，用户选择=" + (answer == DialogResult.Yes ? "是" : "否"));
        if (answer != DialogResult.Yes)
            return;

        _steamBusy = true;
        try
        {
            var (ok, message) = await _service.RestartSteamWithDebugAsync();
            if (!ok)
                MessageBox.Show(message, "SteamRelink", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _steamBusy = false;
        }
    }

    private async Task PromptStartSteamAsync()
    {
        var answer = MessageBox.Show(
            "Steam 当前未运行。\n\n" +
            "SteamRelink 需要以 -cef-enable-debugging 参数启动 Steam，才能在不重启 Steam 的情况下提供回连和悬浮窗功能。\n\n" +
            "是否现在启动 Steam？",
            "SteamRelink · 启动 Steam",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2);
        AppLog.Info("启动提示：Steam 未运行，用户选择=" + (answer == DialogResult.Yes ? "是" : "否"));
        if (answer != DialogResult.Yes)
            return;

        _steamBusy = true;
        try
        {
            var (ok, message) = await _service.StartSteamWithDebugAsync();
            if (!ok)
                MessageBox.Show(message, "SteamRelink", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _steamBusy = false;
        }
    }

    // ---------- misc ----------

    private static void OpenLog()
    {
        try
        {
            Directory.CreateDirectory(AppLog.LogDirectory);
            if (File.Exists(AppLog.LogPath))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{AppLog.LogPath}\"") { UseShellExecute = true });
            else
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{AppLog.LogDirectory}\"") { UseShellExecute = true });
        }
        catch
        {
            // Ignore.
        }
    }

    public async void ExitApp()
    {
        if (_exited)
            return;
        _exited = true;
        // Mark normal exit immediately so the guardian never restarts a user-quit instance.
        ProcessGuardian.MarkGracefulExit();
        try { _startupTimer.Stop(); _startupTimer.Dispose(); } catch { }
        try { _tray.Visible = false; } catch { }

        try
        {
            Task cleanup = Task.Run(async () =>
            {
                try { await _service.StopAsync(); } catch { }
                try { ProxyRepairService.Shutdown(); } catch { }
            });
            // Hard ceiling of 4s so cleanup can never hang the app or trigger watchdog false positives.
            await Task.WhenAny(cleanup, Task.Delay(4000));
        }
        catch { }

        try { _service.Dispose(); } catch { }
        try { _callback.Dispose(); } catch { }
        try { _settingsForm.ForceClose(); _settingsForm.Dispose(); } catch { }
        try
        {
            _tray.Dispose();
            _menu.Dispose();
            _trayIcon?.Dispose();
            _invoker.Dispose();
        }
        catch
        {
            // Ignore shutdown cleanup races.
        }
        ProcessGuardian.StopLocalHeartbeatForExit();
        ExitThread();
    }
}