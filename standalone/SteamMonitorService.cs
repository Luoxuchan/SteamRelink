using System.Windows.Forms;

namespace SteamRelink;

internal enum SteamLinkState
{
    Unknown,
    Waiting,
    NotRunning,
    DebugDisabled,
    Connected,
    Disconnected,
    Reconnecting,
}

internal enum NotifyKind
{
    Startup,
    Disconnect,
    AutoReconnectSuccess,
    AutoReconnectFailed,
    ManualResult,
}

internal sealed class MonitorSnapshot
{
    public SteamLinkState State { get; init; } = SteamLinkState.Unknown;
    public bool DebugReady { get; init; }
    public bool AutoReconnectEnabled { get; init; }
    public int PeriodSeconds { get; init; } = 30;
    public OverlayDisplayMode MainOverlayMode { get; init; } = OverlayDisplayMode.WhenDisconnected;
    public OverlayDisplayMode FriendsOverlayMode { get; init; } = OverlayDisplayMode.Always;
    public bool MainOverlayInjected { get; init; }
    public bool FriendsOverlayInjected { get; init; }
    public string? LastReconnectText { get; init; }
    public DateTime UpdatedAt { get; init; }

    public string StateText => State switch
    {
        SteamLinkState.Connected => "Steam 已连接（在线）",
        SteamLinkState.Disconnected => "Steam 已断连",
        SteamLinkState.Reconnecting => "Steam 已断连 · 正在回连…",
        SteamLinkState.DebugDisabled => "Steam 正在运行，但未启用回连端口",
        SteamLinkState.NotRunning => "Steam 未运行",
        SteamLinkState.Waiting => "正在等待 Steam 界面就绪…",
        _ => "正在检测 Steam 状态…",
    };

    public string AutoStatusText => AutoReconnectEnabled
        ? $"已开启 · 断联后立即回连，失败每 {AppSettings.PeriodLabel(PeriodSeconds)}重试"
        : "已关闭";

    public string OverlayStatusText
    {
        get
        {
            var mainLabel = AppSettings.OverlayModeText(MainOverlayMode);
            var friendsLabel = AppSettings.OverlayModeText(FriendsOverlayMode);
            if (!DebugReady)
                return $"主界面 {mainLabel} · 好友界面 {friendsLabel}（等待 Steam 就绪）";
            return $"主界面 {mainLabel} {(MainOverlayInjected ? "✓" : "—")} · 好友界面 {friendsLabel} {(FriendsOverlayInjected ? "✓" : "未打开")}";
        }
    }
}

/// <summary>
/// Background brain of SteamRelink: polls Steam's connection state over CDP, drives the
/// in-Steam overlays, and performs manual / automatic reconnects with notifications.
/// </summary>
internal sealed class SteamMonitorService : IDisposable
{
    public const int PollIntervalMs = 1000;

    private static readonly TimeSpan DisconnectDebounce = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan NoSteamGrace = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan SteamUptimeGrace = TimeSpan.FromSeconds(12);

    private readonly int _port;
    private readonly AppSettings _settings;
    private readonly LocalCallbackServer _callback;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _stateLock = new();
    private readonly object _manualLock = new();
    private Task? _loopTask;
    private MonitorSnapshot _snapshot = new();
    private bool _disposed;

    // Loop-owned state.
    private DateTime _noPortSince = DateTime.MinValue;
    private DateTime _notRunningSince = DateTime.MinValue;
    private DateTime? _disconnectedSince;
    private bool _disconnectNotified;
    private DateTime? _pendingAutoStart;
    private DateTime? _pendingManualStart;
    private DateTime? _nextAutoStart;
    private int _autoFailCount;
    private string? _lastReconnectText;
    private bool _steamActionInProgress;
    private DateTime _steamActionGraceUntil = DateTime.MinValue;
    private bool _startupNotified;

    // Cross-thread manual request slot.
    private int _manualRequestCount;
    private string _manualSource = string.Empty;

    public SteamMonitorService(int port, AppSettings settings, LocalCallbackServer callback)
    {
        _port = port;
        _settings = settings;
        _callback = callback;
        _callback.ReconnectRequested += OnOverlayReconnectRequested;
        _snapshot = BuildSnapshot(SteamLinkState.Unknown, debugReady: false, mainInjected: false, friendsInjected: false);
    }

    public MonitorSnapshot CurrentSnapshot
    {
        get
        {
            lock (_stateLock)
                return _snapshot;
        }
    }

    public event Action<MonitorSnapshot>? SnapshotChanged;

    public event Action<string, string, ToolTipIcon>? NotificationRequested;

    public void Start()
    {
        if (_loopTask is not null)
            return;
        _loopTask = Task.Run(RunLoopAsync);
    }

    public void OnSettingsChanged()
    {
        AppLog.Info($"设置已应用：自动回连={(_settings.AutoReconnect ? "开" : "关")}，周期={_settings.NormalizedPeriod()} 秒，悬浮窗={_settings.OverlayModeLabel}，隐藏托盘={(_settings.HideTrayIcon ? "开" : "关")}，托盘图标风格={_settings.TrayIconStyleLabel}，总通知={(_settings.NotificationsEnabled ? "开" : "关")}");
    }

    public void TriggerManualReconnect(string source)
    {
        lock (_manualLock)
        {
            _manualSource = source;
            Interlocked.Increment(ref _manualRequestCount);
        }
    }

    private void OnOverlayReconnectRequested()
    {
        AppLog.Info("收到悬浮窗回连请求");
        TriggerManualReconnect("悬浮窗");
    }

    public void RaiseStartupNotification()
    {
        if (_startupNotified)
            return;
        _startupNotified = true;
        Notify(NotifyKind.Startup, "SteamRelink 已启动", "正在后台监测 Steam 连接状态。");
    }

    public Task<(bool Ok, string Message)> StartSteamWithDebugAsync()
    {
        var exe = SteamDiscovery.FindSteamExe();
        if (exe is null)
            return Task.FromResult((false, "未找到 Steam 安装目录（steam.exe）。"));

        _steamActionInProgress = true;
        _steamActionGraceUntil = DateTime.UtcNow.AddSeconds(75);
        AppLog.Info("正在以重连模式启动 Steam…");
        var result = SteamLauncher.StartWithDebugging(exe);
        AppLog.Info(result.Message);
        _steamActionInProgress = false;
        _steamActionGraceUntil = result.Ok ? DateTime.UtcNow.AddSeconds(75) : DateTime.MinValue;
        return Task.FromResult(result);
    }

    public async Task<(bool Ok, string Message)> RestartSteamWithDebugAsync()
    {
        var exe = SteamDiscovery.FindSteamExe();
        if (exe is null)
            return (false, "未找到 Steam 安装目录（steam.exe）。");

        _steamActionInProgress = true;
        _steamActionGraceUntil = DateTime.UtcNow.AddSeconds(75);
        AppLog.Info("正在重启 Steam（启用本地重连端口）…");
        try
        {
            var result = await SteamLauncher.RestartWithDebuggingAsync(exe).ConfigureAwait(false);
            AppLog.Info(result.Message);
            _steamActionGraceUntil = result.Ok ? DateTime.UtcNow.AddSeconds(75) : DateTime.MinValue;
            return result;
        }
        finally
        {
            _steamActionInProgress = false;
        }
    }

    public async Task StopAsync()
    {
        try { _cts.Cancel(); } catch { }
        if (_loopTask is not null)
        {
            try { await Task.WhenAny(_loopTask, Task.Delay(1500)).ConfigureAwait(false); } catch { }
        }

        try
        {
            using var cleanupCts = new CancellationTokenSource(1200);
            await CdpClient.CleanupOverlaysAsync(_port, cleanupCts.Token).ConfigureAwait(false);
        }
        catch
        {
            // Best effort only.
        }
    }

    // ---------- main loop ----------

    private async Task RunLoopAsync()
    {
        AppLog.Info($"监测服务已启动（端口 {_port}，自动回连={(_settings.AutoReconnect ? "开" : "关")}，周期={_settings.NormalizedPeriod()} 秒）");
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                await TickAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_cts.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                AppLog.Error("监测循环异常：" + ex.Message);
            }

            try
            {
                await Task.Delay(PollIntervalMs, _cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task TickAsync()
    {
        var ct = _cts.Token;

        bool manualPending = false;
        string manualSource = string.Empty;
        if (Volatile.Read(ref _manualRequestCount) > 0)
        {
            lock (_manualLock)
            {
                if (_manualRequestCount > 0)
                {
                    _manualRequestCount = 0;
                    manualPending = true;
                    manualSource = _manualSource;
                }
            }
        }

        var probe = await CdpClient.ProbeAsync(_port, ct).ConfigureAwait(false);
        var steamRunning = SteamDiscovery.IsSteamRunning();
        ConnectionStatus? conn = null;
        if (probe == ProbeState.Ready)
            conn = await CdpClient.GetConnectionStatusAsync(_port, ct).ConfigureAwait(false);

        var now = DateTime.UtcNow;
        SteamLinkState baseState;
        var debugReady = false;

        if (_steamActionInProgress || (now < _steamActionGraceUntil && probe != ProbeState.Ready))
        {
            baseState = SteamLinkState.Waiting;
            _noPortSince = DateTime.MinValue;
            _notRunningSince = DateTime.MinValue;
        }
        else if (probe == ProbeState.Ready)
        {
            _noPortSince = DateTime.MinValue;
            _notRunningSince = DateTime.MinValue;
            if (conn is { Ok: true })
            {
                debugReady = true;
                baseState = conn.Online ? SteamLinkState.Connected : SteamLinkState.Disconnected;
            }
            else
            {
                baseState = SteamLinkState.Waiting;
            }
        }
        else if (probe == ProbeState.WaitingForUi)
        {
            _noPortSince = DateTime.MinValue;
            _notRunningSince = DateTime.MinValue;
            baseState = SteamLinkState.Waiting;
        }
        else
        {
            if (steamRunning)
            {
                _notRunningSince = DateTime.MinValue;
                if (_noPortSince == DateTime.MinValue)
                    _noPortSince = now;
                var uptime = SteamDiscovery.GetSteamProcessUptime();
                var mature = uptime is null || uptime.Value >= SteamUptimeGrace;
                baseState = (mature || now - _noPortSince >= TimeSpan.FromSeconds(8))
                    ? SteamLinkState.DebugDisabled
                    : SteamLinkState.Waiting;
            }
            else
            {
                _noPortSince = DateTime.MinValue;
                if (_notRunningSince == DateTime.MinValue)
                    _notRunningSince = now;
                baseState = now - _notRunningSince >= NoSteamGrace
                    ? SteamLinkState.NotRunning
                    : SteamLinkState.Waiting;
            }
        }

        if (manualPending)
            await HandleManualRequestAsync(baseState, manualSource, now, ct).ConfigureAwait(false);

        if (baseState == SteamLinkState.Connected)
        {
            if (_pendingAutoStart is not null)
                CompleteAutoSuccess();
            if (_pendingManualStart is not null)
                CompleteManualSuccess();
            ResetDisconnectedTracking();
        }
        else if (baseState == SteamLinkState.Disconnected)
        {
            _disconnectedSince ??= now;

            if (!_disconnectNotified && now - _disconnectedSince.Value >= DisconnectDebounce)
            {
                _disconnectNotified = true;
                AppLog.Warn("检测到 Steam 断联");
                var detail = _settings.AutoReconnect
                    ? "已检测到 Steam 断联，将自动尝试重新连接。"
                    : "已检测到 Steam 断联，自动回连已关闭，可点击悬浮窗或托盘菜单手动重连。";
                Notify(NotifyKind.Disconnect, "Steam 连接已断开", detail, error: true);
                if (_settings.AutoReconnect)
                    _nextAutoStart = now;
            }

            if (_pendingAutoStart is DateTime autoStarted && now - autoStarted >= AttemptTimeout)
            {
                _pendingAutoStart = null;
                _autoFailCount++;
                var period = _settings.NormalizedPeriod();
                _lastReconnectText = $"{DateTime.Now:HH:mm:ss} 自动回连失败（第 {_autoFailCount} 次）";
                AppLog.Warn($"自动回连失败（第 {_autoFailCount} 次尝试），将在 {period} 秒后重试");
                Notify(NotifyKind.AutoReconnectFailed, "自动重连失败", $"第 {_autoFailCount} 次自动重连后 Steam 仍未恢复连接，将在 {AppSettings.PeriodLabel(period)}后重试。", error: true);
                _nextAutoStart = autoStarted + TimeSpan.FromSeconds(period);
                if (_nextAutoStart < now.AddSeconds(1))
                    _nextAutoStart = now.AddSeconds(1);
            }

            if (_pendingManualStart is DateTime manualStarted && now - manualStarted >= AttemptTimeout)
            {
                _pendingManualStart = null;
                _lastReconnectText = $"{DateTime.Now:HH:mm:ss} 手动重连失败";
                AppLog.Warn("手动重连未在超时时间内恢复连接");
                Notify(NotifyKind.ManualResult, "重连失败", "已尝试重新连接 Steam，但仍未恢复在线。请检查网络或代理后重试。", error: true);
                if (_settings.AutoReconnect && _nextAutoStart is null)
                    _nextAutoStart = now;
            }

            if (_settings.AutoReconnect && _disconnectNotified && !_steamActionInProgress
                && _pendingAutoStart is null && _pendingManualStart is null)
            {
                // Also covers the case where the user turns auto-reconnect on while Steam is already disconnected.
                _nextAutoStart ??= now;
                if (now >= _nextAutoStart.Value)
                    await StartAutoAttemptAsync(ct).ConfigureAwait(false);
            }
        }
        else
        {
            ResetDisconnectedTracking();
        }

        var displayState = baseState;
        if (baseState == SteamLinkState.Disconnected && (_pendingAutoStart is not null || _pendingManualStart is not null))
            displayState = SteamLinkState.Reconnecting;

        var mainInjected = false;
        var friendsInjected = false;
        if (debugReady)
        {
            var phase = displayState switch
            {
                SteamLinkState.Connected => "online",
                SteamLinkState.Reconnecting => "reconnecting",
                _ => "disconnected",
            };
            var disconnectedVisible = displayState is SteamLinkState.Disconnected or SteamLinkState.Reconnecting;
            var mainVisible = _settings.MainOverlayMode switch
            {
                OverlayDisplayMode.Always => true,
                OverlayDisplayMode.WhenDisconnected => disconnectedVisible,
                _ => false,
            };
            var friendsVisible = _settings.FriendsOverlayMode switch
            {
                OverlayDisplayMode.Always => true,
                OverlayDisplayMode.WhenDisconnected => disconnectedVisible,
                _ => false,
            };

            try
            {
                var mainScript = OverlayScripts.BuildSyncScript(OverlayScripts.MainVariant, _callback.Port, _callback.Token, mainVisible, phase);
                mainInjected = await CdpClient.SyncOverlayAsync(_port, OverlayScripts.MainVariant, mainScript, ct).ConfigureAwait(false);

                var friendsScript = OverlayScripts.BuildSyncScript(OverlayScripts.FriendsVariant, _callback.Port, _callback.Token, friendsVisible, phase);
                friendsInjected = await CdpClient.SyncOverlayAsync(_port, OverlayScripts.FriendsVariant, friendsScript, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_cts.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                AppLog.Warn("同步悬浮窗失败：" + ex.Message);
            }
        }

        PublishSnapshot(displayState, debugReady, mainInjected, friendsInjected);
    }

    private async Task HandleManualRequestAsync(SteamLinkState baseState, string source, DateTime now, CancellationToken ct)
    {
        if (_steamActionInProgress || baseState is SteamLinkState.Waiting or SteamLinkState.DebugDisabled or SteamLinkState.NotRunning or SteamLinkState.Unknown)
        {
            var message = baseState switch
            {
                SteamLinkState.DebugDisabled => "Steam 正在运行但未启用回连端口，请先重启 Steam。",
                SteamLinkState.NotRunning => "Steam 未运行，无法执行重连。",
                _ => "Steam 尚未就绪，请稍候再试。",
            };
            _lastReconnectText = $"{DateTime.Now:HH:mm:ss} 手动重连失败";
            AppLog.Warn($"手动重连失败（{source}）：{message}");
            Notify(NotifyKind.ManualResult, "重连失败", message, error: true);
            return;
        }

        if (_pendingAutoStart is not null)
        {
            _pendingAutoStart = null;
            _nextAutoStart = now;
        }
        _pendingManualStart = null;

        var wasOnline = baseState == SteamLinkState.Connected;
        AppLog.Info($"手动重连（来源：{source}）…");
        try
        {
            var result = await CdpClient.ReconnectAsync(_port, ct).ConfigureAwait(false);
            var parts = new List<string>();
            if (result.Reconnect) parts.Add("SteamClient.User.Reconnect()");
            if (result.GoOnline) parts.Add("SteamClient.User.GoOnline()");
            if (result.Friends) parts.Add(result.FriendsManager ? "WebLogonManager.ReconnectNow()" : "好友界面 Reconnect()");

            if (!result.Ok)
            {
                var message = "Steam 未提供可用的重连接口" + (result.Errors.Count > 0 ? "：" + string.Join("；", result.Errors) : string.Empty);
                _lastReconnectText = $"{DateTime.Now:HH:mm:ss} 手动重连失败";
                AppLog.Error($"手动重连失败：{message}");
                Notify(NotifyKind.ManualResult, "重连失败", message, error: true);
                return;
            }

            if (wasOnline)
            {
                _lastReconnectText = $"{DateTime.Now:HH:mm:ss} 手动重连完成（Steam 在线）";
                AppLog.Info("手动重连完成：Steam 当前已在线，已发送重连请求（" + string.Join(" + ", parts) + "）");
                Notify(NotifyKind.ManualResult, "重连完成", "Steam 当前已在线，已发送一次重连请求。");
            }
            else
            {
                _pendingManualStart = now;
                _lastReconnectText = $"{DateTime.Now:HH:mm:ss} 正在手动重连…";
                AppLog.Info("已发送手动重连请求，等待 Steam 恢复连接：" + string.Join(" + ", parts));
            }
        }
        catch (Exception ex)
        {
            _lastReconnectText = $"{DateTime.Now:HH:mm:ss} 手动重连失败";
            AppLog.Error($"手动重连失败：{ex.Message}");
            Notify(NotifyKind.ManualResult, "重连失败", "重连请求发送失败：" + ex.Message, error: true);
        }
    }

    private async Task StartAutoAttemptAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        _pendingAutoStart = now;
        _nextAutoStart = null;
        var attempt = _autoFailCount + 1;
        AppLog.Info($"自动回连：开始第 {attempt} 次尝试");
        try
        {
            var result = await CdpClient.ReconnectAsync(_port, ct).ConfigureAwait(false);
            if (result.Ok)
            {
                var parts = new List<string>();
                if (result.Reconnect) parts.Add("SteamClient.User.Reconnect()");
                if (result.GoOnline) parts.Add("SteamClient.User.GoOnline()");
                if (result.Friends) parts.Add("好友界面 Reconnect()");
                AppLog.Info("自动回连请求已发送：" + string.Join(" + ", parts));
            }
            else
            {
                AppLog.Warn("自动回连接口不可用：" + string.Join("；", result.Errors));
            }
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLog.Error("自动回连请求发送失败：" + ex.Message);
        }
    }

    private void CompleteAutoSuccess()
    {
        _pendingAutoStart = null;
        _nextAutoStart = null;
        var attempts = _autoFailCount + 1;
        _autoFailCount = 0;
        _lastReconnectText = $"{DateTime.Now:HH:mm:ss} 自动重连成功（第 {attempts} 次尝试）";
        AppLog.Info($"自动回连成功（第 {attempts} 次尝试），Steam 已恢复在线");
        Notify(NotifyKind.AutoReconnectSuccess, "自动重连成功", "Steam 已恢复在线连接。");
    }

    private void CompleteManualSuccess()
    {
        _pendingManualStart = null;
        _lastReconnectText = $"{DateTime.Now:HH:mm:ss} 手动重连成功";
        AppLog.Info("手动重连成功，Steam 已恢复在线");
        Notify(NotifyKind.ManualResult, "重连成功", "Steam 已恢复在线连接。");
    }

    private void ResetDisconnectedTracking()
    {
        _disconnectedSince = null;
        _disconnectNotified = false;
        _pendingAutoStart = null;
        _pendingManualStart = null;
        _nextAutoStart = null;
        _autoFailCount = 0;
    }

    // ---------- snapshot / notifications ----------

    private MonitorSnapshot BuildSnapshot(SteamLinkState state, bool debugReady, bool mainInjected, bool friendsInjected) => new()
    {
        State = state,
        DebugReady = debugReady,
        AutoReconnectEnabled = _settings.AutoReconnect,
        PeriodSeconds = _settings.NormalizedPeriod(),
        MainOverlayMode = _settings.MainOverlayMode,
        FriendsOverlayMode = _settings.FriendsOverlayMode,
        MainOverlayInjected = mainInjected,
        FriendsOverlayInjected = friendsInjected,
        LastReconnectText = _lastReconnectText,
        UpdatedAt = DateTime.Now,
    };

    private static bool SameSnapshot(MonitorSnapshot a, MonitorSnapshot b) =>
        a.State == b.State
        && a.DebugReady == b.DebugReady
        && a.AutoReconnectEnabled == b.AutoReconnectEnabled
        && a.PeriodSeconds == b.PeriodSeconds
        && a.MainOverlayMode == b.MainOverlayMode
        && a.FriendsOverlayMode == b.FriendsOverlayMode
        && a.MainOverlayInjected == b.MainOverlayInjected
        && a.FriendsOverlayInjected == b.FriendsOverlayInjected
        && a.LastReconnectText == b.LastReconnectText;

    private void PublishSnapshot(SteamLinkState state, bool debugReady, bool mainInjected, bool friendsInjected)
    {
        var next = BuildSnapshot(state, debugReady, mainInjected, friendsInjected);
        MonitorSnapshot previous;
        lock (_stateLock)
        {
            previous = _snapshot;
            if (SameSnapshot(previous, next))
                return;
            _snapshot = next;
        }

        if (previous.State != next.State)
            AppLog.Info($"状态变化：{previous.State} → {next.State}（{next.StateText}）");
        try { SnapshotChanged?.Invoke(next); } catch (Exception ex) { AppLog.Warn("状态事件处理异常：" + ex.Message); }
    }

    private void Notify(NotifyKind kind, string title, string message, bool error = false)
    {
        AppLog.Info($"通知[{KindLabel(kind)}]：{title} - {message}");
        if (!_settings.NotificationsEnabled)
            return;

        var enabled = kind switch
        {
            NotifyKind.Startup => _settings.NotifyOnStartup,
            NotifyKind.Disconnect => _settings.NotifyOnDisconnect,
            NotifyKind.AutoReconnectSuccess => _settings.NotifyOnAutoReconnectSuccess,
            NotifyKind.AutoReconnectFailed => _settings.NotifyOnAutoReconnectFailure,
            NotifyKind.ManualResult => _settings.NotifyOnManualReconnectResult,
            _ => false,
        };
        if (!enabled)
            return;

        try { NotificationRequested?.Invoke(title, message, error ? ToolTipIcon.Error : ToolTipIcon.Info); } catch { }
    }

    private static string KindLabel(NotifyKind kind) => kind switch
    {
        NotifyKind.Startup => "启动通知",
        NotifyKind.Disconnect => "断连通知",
        NotifyKind.AutoReconnectSuccess => "自动重连成功通知",
        NotifyKind.AutoReconnectFailed => "自动重连失败尝试通知",
        NotifyKind.ManualResult => "手动重连结果通知",
        _ => kind.ToString(),
    };

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try { _callback.ReconnectRequested -= OnOverlayReconnectRequested; } catch { }
        try { _cts.Cancel(); } catch { }
        _cts.Dispose();
    }
}