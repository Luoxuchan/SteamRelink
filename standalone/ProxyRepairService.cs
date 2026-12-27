using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SteamRelink;

internal sealed record ProxyRepairResult(
    bool Attempted,
    bool Repaired,
    string Message,
    string? OldProxyServer,
    bool ContentCacheRefreshed = false,
    bool WaitingForContentRetry = false,
    Task<bool>? BackgroundCompletion = null)
{
    public static ProxyRepairResult Skipped(string message) => new(false, false, message, null);
}

internal sealed class ProxySystemState
{
    public bool EffectiveProxyEnabled { get; init; }
    public bool AutoDetect { get; init; }
    public string? AutoConfigUrl { get; init; }
    public string? EffectiveProxy { get; init; }
    public int ProxyEnableValue { get; init; }
    public bool ProxyEnableExists { get; init; }
    public string? ProxyEnableKind { get; init; }
    public string? ProxyServer { get; init; }
    public bool ProxyServerExists { get; init; }
    public string? ProxyServerKind { get; init; }

    public bool HasAutoConfig => AutoDetect || !string.IsNullOrWhiteSpace(AutoConfigUrl);

    /// <summary>System proxy is switched off (and no PAC/auto-detect is active).</summary>
    public bool IsDirectMode => !EffectiveProxyEnabled && !HasAutoConfig;
}

internal sealed class ProxyRepairRecovery
{
    public int ProxyEnable { get; set; }
    public string? ProxyEnableKind { get; set; }
    public bool ProxyEnableExists { get; set; } = true;
    public string? ProxyServer { get; set; }
    public string? ProxyServerKind { get; set; }
    public bool ProxyServerExists { get; set; }
    public DateTime CreatedAt { get; set; }
}

/// <summary>
/// Works around a Steam HTTP client bug: when the Windows system proxy is switched off,
/// Steam's proxy re-discovery takes an early-out that leaves the previous proxy address
/// ("127.0.0.1:7897") active, so downloads keep failing until Steam is restarted.
///
/// Steam's parser only clears/replaces its cached proxy when WinHTTP returns a non-empty
/// proxy string. We briefly present a harmless all-protocol "http=:0;https=:0" value
/// (parsed as empty host / port 0 = no proxy), bump Steam's HTTP client generation with
/// test_os_suspend/test_resume, and then restore the user's registry values verbatim.
///
/// Steam's content/download HTTP client only re-discovers the proxy when it makes its next
/// request. After a "No connection" failure Steam's download scheduler waits ~30 seconds
/// before retrying, so when recent content-log lines show traffic still going through an old
/// proxy we keep the probe value in place in a background watcher until the downloader retries
/// (and logs a direct connection), or until a bounded timeout. The watcher never overwrites an
/// external change made by the user or a proxy client while it is waiting. A small recovery
/// marker guards against the process being killed during the window.
/// </summary>
internal static class ProxyRepairService
{
    private const string InternetSettingsKey = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
    private const string DummyProxyServer = "http=:0;https=:0";
    private const string MarkerFileName = "proxy-repair-recovery.json";

    // Steam's download scheduler backs off for up to 30 seconds after "No connection", and the
    // auto-update scheduler may only retry every ~2 minutes when left alone; keep the evidence and
    // retry windows comfortably wider than those intervals.
    private static readonly TimeSpan ContentRetryWindow = TimeSpan.FromSeconds(36);
    private static readonly TimeSpan StaleEvidenceWindow = TimeSpan.FromMinutes(4);

    private static readonly Regex ContentLogLineRegex = new(
        @"^\[(?<time>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2})\]\s+HTTP[^\s]*\s+\([^)]*\)\s+-\s+\S+\s+\((?<target>[^/]+?)\s*/\s*(?<proxy>[^,]+?),\s*host:",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ContentConnectionRegex = new(
        @"\((?<target>[^()\s]+):(?<targetPort>\d+)\s*/\s*(?<proxy>[^(),\s]+):(?<proxyPort>\d+),\s*host:",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly object BackgroundGate = new();
    private static Task<bool>? _backgroundTask;
    private static CancellationTokenSource? _backgroundCts;

    private static string MarkerPath => Path.Combine(AppLog.LogDirectory, MarkerFileName);

    [StructLayout(LayoutKind.Sequential)]
    private struct WinHttpProxyConfig
    {
        [MarshalAs(UnmanagedType.Bool)]
        public bool AutoDetect;
        public IntPtr AutoConfigUrl;
        public IntPtr Proxy;
        public IntPtr ProxyBypass;
    }

    [DllImport("winhttp.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WinHttpGetIEProxyConfigForCurrentUser(out WinHttpProxyConfig config);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalFree(IntPtr memory);

    public static ProxySystemState ReadSystemProxyState()
    {
        WinHttpProxyConfig cfg = default;
        var apiOk = false;
        var autoDetect = false;
        string autoUrl = string.Empty;
        string apiProxy = string.Empty;
        try
        {
            apiOk = WinHttpGetIEProxyConfigForCurrentUser(out cfg);
            if (apiOk)
            {
                autoDetect = cfg.AutoDetect;
                if (cfg.AutoConfigUrl != IntPtr.Zero)
                    autoUrl = Marshal.PtrToStringUni(cfg.AutoConfigUrl) ?? string.Empty;
                if (cfg.Proxy != IntPtr.Zero)
                    apiProxy = Marshal.PtrToStringUni(cfg.Proxy) ?? string.Empty;
            }
        }
        catch
        {
            apiOk = false;
        }
        finally
        {
            if (apiOk)
            {
                if (cfg.AutoConfigUrl != IntPtr.Zero) GlobalFree(cfg.AutoConfigUrl);
                if (cfg.Proxy != IntPtr.Zero) GlobalFree(cfg.Proxy);
                if (cfg.ProxyBypass != IntPtr.Zero) GlobalFree(cfg.ProxyBypass);
            }
        }

        var enableValue = 0;
        var enableExists = false;
        string? enableKind = null;
        string? server = null;
        var serverExists = false;
        string? serverKind = null;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(InternetSettingsKey, writable: false);
            if (key is not null)
            {
                enableExists = key.GetValueNames().Contains("ProxyEnable", StringComparer.OrdinalIgnoreCase);
                if (enableExists)
                {
                    enableKind = key.GetValueKind("ProxyEnable").ToString();
                    enableValue = ToInt(key.GetValue("ProxyEnable"));
                }

                serverExists = key.GetValueNames().Contains("ProxyServer", StringComparer.OrdinalIgnoreCase);
                if (serverExists)
                {
                    serverKind = key.GetValueKind("ProxyServer").ToString();
                    server = key.GetValue("ProxyServer") as string;
                }
            }
        }
        catch
        {
            // Fall back to WinHTTP observations below.
        }

        bool effectiveEnabled;
        if (apiOk)
        {
            effectiveEnabled = autoDetect || !string.IsNullOrWhiteSpace(autoUrl) || !string.IsNullOrWhiteSpace(apiProxy);
        }
        else
        {
            effectiveEnabled = enableValue != 0 || !string.IsNullOrWhiteSpace(server);
        }

        return new ProxySystemState
        {
            EffectiveProxyEnabled = effectiveEnabled,
            AutoDetect = autoDetect,
            AutoConfigUrl = autoUrl,
            EffectiveProxy = apiProxy,
            ProxyEnableValue = enableValue,
            ProxyEnableExists = enableExists,
            ProxyEnableKind = enableKind,
            ProxyServer = server,
            ProxyServerExists = serverExists,
            ProxyServerKind = serverKind,
        };
    }

    private static int ToInt(object? value) => value switch
    {
        int i => i,
        long l => unchecked((int)l),
        uint u => unchecked((int)u),
        short s => s,
        byte b => b,
        string str when int.TryParse(str, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
        _ => 0,
    };

    private static bool IsRegistryStillProbe()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(InternetSettingsKey, writable: false);
            if (key is null)
                return false;
            var enable = key.GetValue("ProxyEnable");
            var server = key.GetValue("ProxyServer") as string;
            return ToInt(enable) != 0 && string.Equals(server, DummyProxyServer, StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Restores registry values if a previous run was interrupted during a proxy repair.</summary>
    public static void RecoverInterruptedRepair()
    {
        try
        {
            if (!File.Exists(MarkerPath))
                return;

            var json = File.ReadAllText(MarkerPath, Encoding.UTF8);
            var marker = JsonSerializer.Deserialize<ProxyRepairRecovery>(json);
            if (marker is null)
            {
                File.Delete(MarkerPath);
                return;
            }

            if (!IsRegistryStillProbe())
            {
                AppLog.Info("检测到上次代理缓存修复的恢复标记，但系统代理设置已被修改；保留当前设置并清理标记");
                TryDeleteMarker();
                return;
            }

            AppLog.Warn("检测到上次代理缓存修复被中断，正在恢复原始系统代理设置…");
            RestoreRegistry(marker.ProxyEnable, marker.ProxyEnableExists, marker.ProxyEnableKind,
                marker.ProxyServer, marker.ProxyServerExists, marker.ProxyServerKind);
            File.Delete(MarkerPath);
            AppLog.Info("已恢复被中断修复前的系统代理设置");
        }
        catch (Exception ex)
        {
            AppLog.Error("恢复被中断的代理设置失败：" + ex.Message);
        }
    }

    /// <summary>
    /// Cancels a background content-retry wait (if any) and restores the user's registry values
    /// before SteamRelink exits. Safe to call multiple times.
    /// </summary>
    public static void Shutdown()
    {
        Task<bool>? task;
        CancellationTokenSource? cts;
        lock (BackgroundGate)
        {
            task = _backgroundTask;
            cts = _backgroundCts;
        }

        if (task is null || task.IsCompleted)
            return;

        try { cts?.Cancel(); } catch { }
        try { task.Wait(TimeSpan.FromSeconds(2)); } catch { }

        // Fallback if the watcher did not finish unwinding in time: restore directly from the marker.
        if (!task.IsCompleted)
        {
            try
            {
                if (File.Exists(MarkerPath))
                {
                    var marker = JsonSerializer.Deserialize<ProxyRepairRecovery>(File.ReadAllText(MarkerPath, Encoding.UTF8));
                    if (marker is not null && TryRestoreIfStillProbe(marker))
                        AppLog.Info("退出时已恢复系统代理设置");
                    TryDeleteMarker();
                }
            }
            catch (Exception ex)
            {
                AppLog.Error("退出时恢复系统代理设置失败：" + ex.Message);
            }
        }
    }

    private static bool HasActiveBackgroundRepair()
    {
        lock (BackgroundGate)
            return _backgroundTask is { IsCompleted: false };
    }

    /// <summary>
    /// Attempts the no-restart proxy-cache repair. Safe to call for every reconnect when the
    /// system proxy is off; <paramref name="requireStaleProxyEvidence"/> restricts automatic calls
    /// to cases where Steam's recent content log still shows traffic going through a proxy.
    /// </summary>
    public static async Task<ProxyRepairResult> TryRepairAsync(
        int port,
        bool requireStaleProxyEvidence,
        CancellationToken cancellationToken)
    {
        if (HasActiveBackgroundRepair())
            return ProxyRepairResult.Skipped("已有代理缓存刷新正在等待 Steam 下载器重试");

        var state = ReadSystemProxyState();
        if (state.EffectiveProxyEnabled)
            return ProxyRepairResult.Skipped("系统代理处于开启状态");
        if (state.HasAutoConfig)
            return ProxyRepairResult.Skipped("系统正在使用 PAC/自动配置，跳过代理缓存刷新");

        var staleEvidenceNow = HasRecentStaleProxyEvidence(StaleEvidenceWindow);
        if (requireStaleProxyEvidence && !staleEvidenceNow)
            return ProxyRepairResult.Skipped("未发现 Steam 仍在使用旧代理的迹象");

        var contentLogPath = TryGetContentLogPath();
        var contentStartOffset = contentLogPath is null ? 0 : TryGetFileLength(contentLogPath);
        var repairStartedUtc = DateTime.UtcNow;

        var marker = new ProxyRepairRecovery
        {
            ProxyEnable = state.ProxyEnableExists ? state.ProxyEnableValue : 0,
            ProxyEnableKind = state.ProxyEnableKind,
            ProxyEnableExists = state.ProxyEnableExists,
            ProxyServer = state.ProxyServer,
            ProxyServerKind = state.ProxyServerKind,
            ProxyServerExists = state.ProxyServerExists,
            CreatedAt = DateTime.Now,
        };

        AppLog.Info($"代理缓存修复：系统代理已关闭，临时刷新 Steam 直连代理缓存（旧配置 ProxyEnable={state.ProxyEnableValue}, ProxyServer={state.ProxyServer ?? "<none>"}；近期旧代理迹象={staleEvidenceNow}）");
        WriteMarker(marker);

        var registryModified = false;
        var triggered = false;
        var contentRefreshed = false;
        var externalChange = false;
        Task<bool>? background = null;

        try
        {
            using (var key = Registry.CurrentUser.OpenSubKey(InternetSettingsKey, writable: true)
                   ?? throw new InvalidOperationException("无法打开 Internet Settings 注册表项。"))
            {
                key.SetValue("ProxyServer", DummyProxyServer, RegistryValueKind.String);
                key.SetValue("ProxyEnable", 1, RegistryValueKind.DWord);
            }
            registryModified = true;

            try
            {
                triggered = await CdpClient.RefreshProxyCacheAsync(port, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                AppLog.Warn("代理缓存修复：触发 Steam 刷新失败：" + ex.Message);
                triggered = false;
            }

            if (registryModified && !IsRegistryStillProbe())
            {
                // User or a proxy client changed the registry while we were refreshing: never overwrite it.
                externalChange = true;
                triggered = false;
                AppLog.Warn("代理缓存修复：刷新期间系统代理设置被外部修改，保留当前设置并中止修复");
            }
            else if (triggered && contentLogPath is not null)
            {
                contentRefreshed = ContentLogShowsNewDirectConnection(contentLogPath, contentStartOffset);
            }

            if (triggered && staleEvidenceNow && !contentRefreshed && !externalChange && contentLogPath is not null)
            {
                var deadlineUtc = repairStartedUtc + ContentRetryWindow;
                if (deadlineUtc - DateTime.UtcNow > TimeSpan.FromMilliseconds(500))
                {
                    var cts = new CancellationTokenSource();
                    background = RunBackgroundContentWatchAsync(marker, contentLogPath, contentStartOffset, deadlineUtc, cts.Token);
                    lock (BackgroundGate)
                    {
                        _backgroundTask = background;
                        _backgroundCts = cts;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLog.Error("代理缓存修复准备失败：" + ex.Message);
            return new ProxyRepairResult(true, false, "代理缓存刷新失败：" + ex.Message, state.ProxyServer);
        }
        finally
        {
            if (background is null)
            {
                try
                {
                    if (registryModified && TryRestoreIfStillProbe(marker))
                        AppLog.Info("代理缓存修复：已恢复系统代理设置");
                    TryDeleteMarker();
                }
                catch (Exception ex)
                {
                    AppLog.Error("代理缓存修复：恢复系统代理设置失败：" + ex.Message);
                    // Keep the marker so the next launch can recover the user's settings.
                }
            }
        }

        if (externalChange)
            return new ProxyRepairResult(true, false, "系统代理设置在刷新期间被修改，已中止修复", state.ProxyServer);

        if (!triggered)
            return new ProxyRepairResult(registryModified, false, "未能触发 Steam 刷新代理缓存", state.ProxyServer);

        if (background is not null)
        {
            AppLog.Info("代理缓存修复：已刷新 Steam 登录/网络代理缓存；正在临时保持直连探测窗口并在后台等待内容下载器重试，以清除下载器缓存的旧代理（最长约 30 秒）");
            return new ProxyRepairResult(
                true,
                true,
                "已刷新 Steam 直连代理缓存（后台等待下载器重试以同步内容缓存）",
                state.ProxyServer,
                ContentCacheRefreshed: false,
                WaitingForContentRetry: true,
                BackgroundCompletion: background);
        }

        AppLog.Info(contentRefreshed
            ? "代理缓存修复：已检测到 Steam 内容下载器切换为直连，原设置已恢复"
            : "代理缓存修复：已触发 Steam 重新发现系统代理，原设置已恢复");
        return new ProxyRepairResult(
            true,
            true,
            contentRefreshed ? "已刷新 Steam 直连代理缓存（下载器已切换直连）" : "已刷新 Steam 直连代理缓存",
            state.ProxyServer,
            contentRefreshed);
    }

    /// <summary>
    /// Keeps the harmless probe proxy in place in the background until Steam's content/download
    /// HTTP client retries and logs a direct connection, the bounded deadline expires, the user
    /// changes the system proxy, or SteamRelink exits. Always restores the original values unless
    /// an external change owns the registry.
    /// </summary>
    private static async Task<bool> RunBackgroundContentWatchAsync(
        ProxyRepairRecovery marker,
        string logPath,
        long startOffset,
        DateTime deadlineUtc,
        CancellationToken token)
    {
        var refreshed = false;
        var externalChange = false;
        try
        {
            while (DateTime.UtcNow < deadlineUtc)
            {
                await Task.Delay(220, token).ConfigureAwait(false);

                if (!IsRegistryStillProbe())
                {
                    externalChange = true;
                    AppLog.Info("代理缓存修复：等待期间系统代理设置被外部修改，保留当前设置并结束刷新");
                    break;
                }

                if (ContentLogShowsNewDirectConnection(logPath, startOffset))
                {
                    refreshed = true;
                    // Let the download client finish its discovery write before restoring the registry.
                    await Task.Delay(600, token).ConfigureAwait(false);
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown requested: fall through and restore the user's settings.
        }
        catch (Exception ex)
        {
            AppLog.Warn("代理缓存修复：后台等待内容下载器重试异常：" + ex.Message);
        }
        finally
        {
            try
            {
                if (externalChange)
                {
                    TryDeleteMarker();
                }
                else
                {
                    var restored = TryRestoreIfStillProbe(marker);
                    TryDeleteMarker();
                    if (restored)
                    {
                        if (refreshed)
                            AppLog.Info("代理缓存修复：检测到 Steam 内容下载器已切换为直连，已恢复系统代理设置");
                        else
                            AppLog.Warn("代理缓存修复：等待 Steam 内容下载器重试结束（未确认直连），已恢复系统代理设置；如下载仍失败请再次重连");
                    }
                }
            }
            catch (Exception ex)
            {
                AppLog.Error("代理缓存修复：后台恢复系统代理设置失败：" + ex.Message);
                // Keep the marker so the next launch can recover the user's settings.
            }
        }

        return refreshed;
    }

    private static bool TryRestoreIfStillProbe(ProxyRepairRecovery marker)
    {
        if (!IsRegistryStillProbe())
            return false;
        RestoreRegistry(marker.ProxyEnable, marker.ProxyEnableExists, marker.ProxyEnableKind,
            marker.ProxyServer, marker.ProxyServerExists, marker.ProxyServerKind);
        return true;
    }

    private static string? TryGetContentLogPath()
    {
        try
        {
            var exe = SteamDiscovery.FindSteamExe();
            if (string.IsNullOrEmpty(exe))
                return null;
            var dir = Path.GetDirectoryName(exe);
            if (string.IsNullOrEmpty(dir))
                return null;
            var logPath = Path.Combine(dir, "logs", "content_log.txt");
            return File.Exists(logPath) ? logPath : null;
        }
        catch
        {
            return null;
        }
    }

    private static long TryGetFileLength(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return fs.Length;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>Looks for a newly appended content-log connection line whose target and peer are the same public endpoint (direct connection).</summary>
    private static bool ContentLogShowsNewDirectConnection(string logPath, long startOffset)
    {
        try
        {
            string text;
            using (var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var length = fs.Length;
                if (length == 0)
                    return false;
                var from = length < startOffset ? 0 : startOffset;
                if (from >= length)
                    return false;
                if (length - from > 512 * 1024)
                    from = length - 512 * 1024;
                fs.Seek(from, SeekOrigin.Begin);
                var buffer = new byte[length - from];
                var read = 0;
                while (read < buffer.Length)
                {
                    var n = fs.Read(buffer, read, buffer.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
                text = Encoding.UTF8.GetString(buffer, 0, read);
            }

            foreach (var rawLine in text.Split('\n'))
            {
                var line = rawLine.Trim();
                var match = ContentConnectionRegex.Match(line);
                if (!match.Success)
                    continue;

                var target = match.Groups["target"].Value.Trim();
                var proxy = match.Groups["proxy"].Value.Trim();
                var targetPort = match.Groups["targetPort"].Value;
                var proxyPort = match.Groups["proxyPort"].Value;
                if (targetPort == "0" || proxyPort == "0")
                    continue;
                if (string.IsNullOrEmpty(target) || string.IsNullOrEmpty(proxy))
                    continue;
                if (!string.Equals(target, proxy, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (IsLoopbackHost(target))
                    continue;
                return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsLoopbackHost(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || host == "::1"
        || host.StartsWith("127.", StringComparison.Ordinal);

    private static void WriteMarker(ProxyRepairRecovery marker)
    {
        try
        {
            Directory.CreateDirectory(AppLog.LogDirectory);
            var temp = MarkerPath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(marker, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            File.Move(temp, MarkerPath, overwrite: true);
        }
        catch (Exception ex)
        {
            AppLog.Warn("代理缓存修复：写入恢复标记失败：" + ex.Message);
        }
    }

    private static void TryDeleteMarker()
    {
        try
        {
            if (File.Exists(MarkerPath))
                File.Delete(MarkerPath);
        }
        catch
        {
            // Best effort only.
        }
    }

    private static void RestoreRegistry(
        int proxyEnable,
        bool proxyEnableExists,
        string? proxyEnableKind,
        string? proxyServer,
        bool proxyServerExists,
        string? proxyServerKind)
    {
        using var key = Registry.CurrentUser.OpenSubKey(InternetSettingsKey, writable: true)
            ?? throw new InvalidOperationException("无法打开 Internet Settings 注册表项。");

        if (proxyEnableExists)
        {
            var kind = Enum.TryParse<RegistryValueKind>(proxyEnableKind, out var parsedKind) && parsedKind != RegistryValueKind.Unknown
                ? parsedKind
                : RegistryValueKind.DWord;
            if (kind is RegistryValueKind.String or RegistryValueKind.ExpandString)
                key.SetValue("ProxyEnable", proxyEnable.ToString(CultureInfo.InvariantCulture), kind);
            else
                key.SetValue("ProxyEnable", proxyEnable, RegistryValueKind.DWord);
        }
        else
        {
            key.DeleteValue("ProxyEnable", throwOnMissingValue: false);
        }

        if (proxyServerExists)
        {
            var kind = Enum.TryParse<RegistryValueKind>(proxyServerKind, out var parsedKind) && parsedKind != RegistryValueKind.Unknown
                ? parsedKind
                : RegistryValueKind.String;
            if (kind is RegistryValueKind.String or RegistryValueKind.ExpandString)
                key.SetValue("ProxyServer", proxyServer ?? string.Empty, kind);
            else
                key.SetValue("ProxyServer", proxyServer ?? string.Empty, RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue("ProxyServer", throwOnMissingValue: false);
        }
    }

    /// <summary>
    /// Heuristic check used by automatic reconnects: when the system proxy is off but Steam's
    /// latest content log lines still show a proxy endpoint differing from the target, Steam is
    /// almost certainly stuck with the cached old proxy.
    /// </summary>
    public static bool HasRecentStaleProxyEvidence() => HasRecentStaleProxyEvidence(StaleEvidenceWindow);

    private static bool HasRecentStaleProxyEvidence(TimeSpan window)
    {
        try
        {
            var logPath = TryGetContentLogPath();
            if (logPath is null)
                return false;

            const int tailBytes = 128 * 1024;
            string text;
            using (var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var length = fs.Length;
                var start = Math.Max(0, length - tailBytes);
                fs.Seek(start, SeekOrigin.Begin);
                var buffer = new byte[length - start];
                var read = 0;
                while (read < buffer.Length)
                {
                    var n = fs.Read(buffer, read, buffer.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
                text = Encoding.UTF8.GetString(buffer, 0, read);
            }

            var now = DateTime.Now;
            DateTime? lastWhen = null;
            var lastWasStale = false;
            foreach (var rawLine in text.Split('\n'))
            {
                var line = rawLine.Trim();
                var match = ContentLogLineRegex.Match(line);
                if (!match.Success)
                    continue;
                if (!DateTime.TryParseExact(match.Groups["time"].Value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var when))
                    continue;
                if (when - now > TimeSpan.FromMinutes(2))
                    continue;

                var target = match.Groups["target"].Value.Trim();
                var proxy = match.Groups["proxy"].Value.Trim();
                lastWhen = when;
                lastWasStale = !string.IsNullOrEmpty(proxy) && !string.IsNullOrEmpty(target)
                    && !string.Equals(target, proxy, StringComparison.OrdinalIgnoreCase);
            }

            // Judge by the most recent connection record in the log: if a direct record already
            // followed old proxy-failure records (e.g. a previous repair or download succeeded),
            // there is no stale-proxy evidence anymore.
            if (lastWhen is null)
                return false;
            if (now - lastWhen.Value > window)
                return false;
            return lastWasStale;
        }
        catch
        {
            return false;
        }
    }
}