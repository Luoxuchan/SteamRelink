using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace SteamRelink;

/// <summary>
/// Out-of-process guardian + liveness heartbeats.
///
/// Why this exists:
/// - Main process can vanish silently (external TerminateProcess / sandbox Job cleanup / fail-fast)
///   leaving orphan DOM overlays in Steam, or deadlock on UI/monitor threads.
/// - Guardian runs from a differently named executable copy (SteamRelink.Guardian.&lt;build&gt;.exe)
///   so "kill all SteamRelink.exe" or single-file replacement never takes the guardian down with it.
/// - Guardian itself is launched outside any sandbox Job Object via WMI Win32_Process.Create
///   (spawning service WmiPrvSE is not inside our caller's Job). Replacement main instances are also
///   launched via WMI so restarted instances stay outside sandbox Job lifecycles.
/// - User-initiated exits set Local\SteamRelink.GracefulExit.&lt;pid&gt; so the guardian never fights
///   normal Quit or the self-update hand-off. Unexpected exit / UI or monitor heartbeat stall
///   triggers orphan-overlay cleanup and a rate-limited automatic restart.
/// </summary>
internal static class ProcessGuardian
{
    private const string GracefulEventPrefix = @"Local\SteamRelink.GracefulExit.";
    private const string GuardianMutexPrefix = @"Local\SteamRelink.GuardianFor.";
    private static readonly TimeSpan DefaultStaleThreshold = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan MinimumUptimeBeforeStallCheck = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan MaxRestartsWindow = TimeSpan.FromMinutes(15);
    private const int MaxRestartsInWindow = 5;

    private static readonly object LocalGate = new();
    private static EventWaitHandle? _gracefulExitEvent;
    private static System.Windows.Forms.Timer? _uiHeartbeatTimer;
    private static string? _uiHeartbeatPath;
    private static string? _loopHeartbeatPath;
    private static DateTime _startedUtc;

    private static string GuardianDir => Path.Combine(AppLog.LogDirectory, "Guardian");
    private static string RestartHistoryPath => Path.Combine(GuardianDir, "restart-history.json");

    public static string GracefulExitEventName(int pid) => GracefulEventPrefix + pid.ToString(CultureInfo.InvariantCulture);
    public static string GracefulMarkerPathFor(int pid) => Path.Combine(GuardianDir, $"graceful-exit.{pid}");
    public static string GuardianMutexName(int pid) => GuardianMutexPrefix + pid.ToString(CultureInfo.InvariantCulture);
    public static string UiHeartbeatPathFor(int pid) => Path.Combine(GuardianDir, $"ui-heartbeat.{pid}");
    public static string LoopHeartbeatPathFor(int pid) => Path.Combine(GuardianDir, $"loop-heartbeat.{pid}");

    /// <summary>Called once in TrayAppContext on the UI thread.</summary>
    public static void StartForMainProcess(int cdpPort)
    {
        try
        {
            int pid = Environment.ProcessId;
            _startedUtc = DateTime.UtcNow;
            lock (LocalGate)
            {
                _gracefulExitEvent ??= new EventWaitHandle(false, EventResetMode.ManualReset, GracefulExitEventName(pid));
                _uiHeartbeatPath = UiHeartbeatPathFor(pid);
                _loopHeartbeatPath = LoopHeartbeatPathFor(pid);
                Directory.CreateDirectory(GuardianDir);
                try { if (File.Exists(GracefulMarkerPathFor(pid))) File.Delete(GracefulMarkerPathFor(pid)); } catch { }
                TouchHeartbeat(_uiHeartbeatPath);
                TouchHeartbeat(_loopHeartbeatPath);

                _uiHeartbeatTimer ??= new System.Windows.Forms.Timer { Interval = 4000 };
                _uiHeartbeatTimer.Tick -= OnUiHeartbeatTick;
                _uiHeartbeatTimer.Tick += OnUiHeartbeatTick;
                _uiHeartbeatTimer.Start();
            }

            EnsureStarted(cdpPort);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"初始化守护/心跳机制失败：{ex.Message}");
        }
    }

    private static void OnUiHeartbeatTick(object? sender, EventArgs e)
    {
        lock (LocalGate)
        {
            if (_uiHeartbeatPath is not null)
                TouchHeartbeat(_uiHeartbeatPath);
        }
    }

    /// <summary>Called by the monitor loop at the start of every tick.</summary>
    public static void ReportLoopHeartbeat()
    {
        string? path = _loopHeartbeatPath;
        if (path is null)
            return;
        try { TouchHeartbeat(path); } catch { }
    }

    public static void MarkGracefulExit()
    {
        int pid = Environment.ProcessId;
        try
        {
            Directory.CreateDirectory(GuardianDir);
            File.WriteAllText(GracefulMarkerPathFor(pid), DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture));
        }
        catch { }
        lock (LocalGate)
        {
            try { _gracefulExitEvent?.Set(); } catch { }
        }
    }

    public static void StopLocalHeartbeatForExit()
    {
        MarkGracefulExit();
        try
        {
            lock (LocalGate)
            {
                _uiHeartbeatTimer?.Stop();
                _uiHeartbeatTimer?.Dispose();
                _uiHeartbeatTimer = null;
            }
        }
        catch { }
    }

    private static void TouchHeartbeat(string path)
    {
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture), System.Text.Encoding.ASCII);
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Ensure exactly one guardian is watching this main process PID.</summary>
    public static void EnsureStarted(int cdpPort)
    {
        try
        {
            int pid = Environment.ProcessId;
            // If an existing guardian already holds our per-PID mutex, nothing to do.
            try
            {
                if (Mutex.TryOpenExisting(GuardianMutexName(pid), out var existing))
                {
                    existing.Dispose();
                    return;
                }
            }
            catch { }

            string mainExe = Environment.ProcessPath ?? Application.ExecutablePath;
            if (string.IsNullOrEmpty(mainExe) || !File.Exists(mainExe))
                return;

            Directory.CreateDirectory(GuardianDir);
            CleanupOldGuardianBinaries();

            string guardianExe = Path.Combine(GuardianDir, $"SteamRelink.Guardian.{BuildInfo.BuildNumber}.exe");
            var mainInfo = new FileInfo(mainExe);
            var gInfo = new FileInfo(guardianExe);
            if (!gInfo.Exists || gInfo.Length != mainInfo.Length)
            {
                try
                {
                    string tmpCopy = guardianExe + ".copying";
                    File.Copy(mainExe, tmpCopy, overwrite: true);
                    try
                    {
                        File.Move(tmpCopy, guardianExe, overwrite: true);
                    }
                    catch (IOException) when (File.Exists(guardianExe))
                    {
                        File.Delete(tmpCopy);
                    }
                }
                catch (IOException) when (File.Exists(guardianExe))
                {
                    // Existing guardian binary is already running (locked) and usable.
                }
            }

            string cmd = Quote(guardianExe) + " --watchdog " +
                         pid.ToString(CultureInfo.InvariantCulture) + " " +
                         cdpPort.ToString(CultureInfo.InvariantCulture) + " " +
                         Quote(mainExe);
            string workDir = Path.GetDirectoryName(mainExe) ?? mainExe;

            if (WmiProcessLauncher.TryCreate(cmd, workDir, out int guardianPid))
            {
                AppLog.Info($"独立守护进程已启动（PID {guardianPid}，监控主进程 PID {pid}，已通过 WMI 在沙箱 Job 外启动）");
                return;
            }

            // Fallback: normal Process.Start still provides crash/watchdog coverage if WMI is unavailable.
            var psi = new ProcessStartInfo(guardianExe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = workDir,
            };
            psi.ArgumentList.Add("--watchdog");
            psi.ArgumentList.Add(pid.ToString(CultureInfo.InvariantCulture));
            psi.ArgumentList.Add(cdpPort.ToString(CultureInfo.InvariantCulture));
            psi.ArgumentList.Add(mainExe);
            using var proc = Process.Start(psi);
            AppLog.Warn($"通过 WMI 启动守护进程失败，已改用常规方式启动（PID {proc?.Id.ToString() ?? "?"}）");
        }
        catch (Exception ex)
        {
            AppLog.Warn($"启动守护进程异常：{ex.Message}");
        }
    }

    private static void CleanupOldGuardianBinaries()
    {
        try
        {
            string currentName = $"SteamRelink.Guardian.{BuildInfo.BuildNumber}.exe";
            foreach (var file in Directory.EnumerateFiles(GuardianDir, "SteamRelink.Guardian.*.exe"))
            {
                try
                {
                    if (string.Equals(Path.GetFileName(file), currentName, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if ((DateTime.UtcNow - File.GetLastWriteTimeUtc(file)).TotalHours < 24)
                        continue;
                    File.Delete(file);
                }
                catch { }
            }
            foreach (var file in Directory.EnumerateFiles(GuardianDir, "*.tmp"))
            {
                try
                {
                    if ((DateTime.UtcNow - File.GetLastWriteTimeUtc(file)).TotalHours >= 1)
                        File.Delete(file);
                }
                catch { }
            }
        }
        catch { }
    }

    private static string Quote(string s) => "\"" + s + "\"";

    /// <summary>Entry point for --watchdog mode. Returns process exit code.</summary>
    public static int RunWatchdogMode(string[] args)
    {
        int idx = Array.IndexOf(args, "--watchdog");
        if (idx < 0 || idx + 3 >= args.Length)
            return 1;
        if (!int.TryParse(args[idx + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int watchedPid) || watchedPid <= 0)
            return 1;
        if (!int.TryParse(args[idx + 2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int cdpPort))
            cdpPort = 8080;
        string mainExe = args[idx + 3];

        TimeSpan staleThreshold = DefaultStaleThreshold;
        int sIdx = Array.IndexOf(args, "--stale-sec");
        if (sIdx >= 0 && sIdx + 1 < args.Length &&
            double.TryParse(args[sIdx + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out double sec) && sec >= 5)
        {
            staleThreshold = TimeSpan.FromSeconds(sec);
        }

        using var guardMutex = new Mutex(initiallyOwned: true, GuardianMutexName(watchedPid), out bool ownsMutex);
        if (!ownsMutex)
            return 0;

        AppLog.Info($"守护进程开始监控主进程 PID {watchedPid}（心跳失联阈值 {(int)staleThreshold.TotalSeconds} 秒）");

        // Keep our own handle to the named event open for the entire watch lifetime, so the kernel
        // event object cannot be destroyed when the watched process exits and closes its handle.
        EventWaitHandle gracefulEvent;
        try
        {
            gracefulEvent = new EventWaitHandle(false, EventResetMode.ManualReset, GracefulExitEventName(watchedPid));
        }
        catch
        {
            gracefulEvent = new EventWaitHandle(false, EventResetMode.ManualReset);
        }

        using (gracefulEvent)
        {
            return RunWatchLoop(watchedPid, cdpPort, mainExe, staleThreshold, gracefulEvent);
        }
    }

    private static int RunWatchLoop(int watchedPid, int cdpPort, string mainExe, TimeSpan staleThreshold, EventWaitHandle gracefulEvent)
    {

        int currentPid = watchedPid;
        DateTime currentStart = DateTime.UtcNow;

        while (true)
        {
            int reason = WatchTarget(currentPid, ref currentStart, staleThreshold, gracefulEvent);
            // reason: 0 = graceful exit; 1 = unexpected exit; 2 = unresponsive (heartbeat stalled)

            if (reason == 0)
            {
                CleanupHeartbeatFiles(currentPid);
                AppLog.Info($"守护进程：主程序（PID {currentPid}）为主动正常退出，不执行重启，守护结束");
                return 0;
            }

            string reasonText = reason == 2
                ? "心跳长时间未更新，判定界面或监测线程卡死/无响应"
                : "非主动退出（进程被外部终止或异常结束）";
            AppLog.Error($"守护进程检测到异常：PID {currentPid} {reasonText}");

            if (reason == 2)
                ForceTerminate(currentPid);

            CleanupHeartbeatFiles(currentPid);
            CleanupOverlaysBestEffort(cdpPort);

            if (string.IsNullOrWhiteSpace(mainExe) || !File.Exists(mainExe))
            {
                AppLog.Error($"守护进程找不到主程序路径（{mainExe}），无法自动拉起，退出守护");
                return 3;
            }

            if (!CanRestartWithinLimit(out TimeSpan backoff))
            {
                AppLog.Error($"15 分钟内自动拉起已达 {MaxRestartsInWindow} 次上限，暂停重启以避免重启风暴。请手动启动 SteamRelink。");
                return 4;
            }

            AppLog.Info($"守护进程将在 {(int)backoff.TotalSeconds} 秒后自动拉起 SteamRelink（脱离沙箱 Job 启动）…");
            Thread.Sleep(backoff);

            string cmd = Quote(mainExe) + " --tray";
            string workDir = Path.GetDirectoryName(mainExe) ?? mainExe;
            int newPid = 0;
            bool started = WmiProcessLauncher.TryCreate(cmd, workDir, out newPid);

            // Give WMI launch a moment; if PID wasn't reported or process didn't appear, fallback to Process.Start.
            if (!started || !IsProcessRunning(newPid))
            {
                try
                {
                    var psi = new ProcessStartInfo(mainExe, "--tray")
                    {
                        UseShellExecute = false,
                        WorkingDirectory = workDir,
                    };
                    using var p = Process.Start(psi);
                    newPid = p?.Id ?? 0;
                    started = newPid > 0;
                }
                catch (Exception ex)
                {
                    AppLog.Error($"守护进程拉起主程序失败：{ex.Message}");
                    started = false;
                }
            }

            if (!started || newPid <= 0)
            {
                AppLog.Error("守护进程未能启动新的 SteamRelink 进程，停止本轮拉起尝试");
                return 5;
            }

            AppLog.Info($"守护进程已自动拉起新的 SteamRelink 主进程（PID {newPid}）");
            // Stop watching the old PID right after spawning the replacement; the new instance
            // spawns its own per-PID guardian on startup, so the two never overlap on one target.
            return 0;
        }
    }

    private static int WatchTarget(int pid, ref DateTime startUtc, TimeSpan staleThreshold, EventWaitHandle gracefulEvent)
    {
        // Open a synchronous handle on the process object so PID reuse cannot confuse us and
        // kernel object destruction immediately signals on any form of process termination.
        IntPtr rawHandle = OpenProcess(SynchronizeAccess | ProcessQueryLimitedInformation, false, pid);
            if (rawHandle == IntPtr.Zero)
        {
            if (IsGracefulSignaled(pid, gracefulEvent))
                return 0;
            return 1; // Already gone before we could attach, and not a normal exit.
        }

        using var exitedEvent = new ManualResetEvent(false);
        exitedEvent.SafeWaitHandle = new SafeWaitHandle(rawHandle, ownsHandle: true);

        DateTime uiLastSeen = DateTime.MinValue, uiProgressUtc = DateTime.MinValue;
        DateTime loopLastSeen = DateTime.MinValue, loopProgressUtc = DateTime.MinValue;
        TimeSpan minUptime = TimeSpan.FromTicks(Math.Min(MinimumUptimeBeforeStallCheck.Ticks, staleThreshold.Ticks));
        // Monitor loop ticks can take longer than UI timer ticks (reconnect timeouts), give loop extra margin.
        TimeSpan loopStaleLimit = TimeSpan.FromTicks(Math.Max(staleThreshold.Ticks, TimeSpan.FromSeconds(90).Ticks));

        while (true)
        {
            bool exited = exitedEvent.WaitOne(3000);
            if (exited)
            {
                uint exitCode = 0;
                GetExitCodeProcess(exitedEvent.SafeWaitHandle.DangerousGetHandle(), out exitCode);
                if (IsGracefulSignaled(pid, gracefulEvent))
                    return 0;
                AppLog.Warn($"守护进程捕获到主进程内核退出信号，ExitCode=0x{exitCode:X8}（{(int)exitCode}）");
                return 1;
            }

            try
            {
                using var p = Process.GetProcessById(pid);
                if (p.HasExited)
                    return IsGracefulSignaled(pid, gracefulEvent) ? 0 : 1;
            }
            catch (ArgumentException)
            {
                return IsGracefulSignaled(pid, gracefulEvent) ? 0 : 1;
            }
            catch { }

            if (DateTime.UtcNow - startUtc > minUptime)
            {
                if (IsHeartbeatStale(UiHeartbeatPathFor(pid), staleThreshold, ref uiLastSeen, ref uiProgressUtc, out double uiAge))
                {
                    AppLog.Warn($"守护进程 UI 线程心跳超时（{uiAge:F0} 秒未更新，阈值 {(int)staleThreshold.TotalSeconds} 秒），判定软件本体无响应");
                    return 2;
                }
                if (IsHeartbeatStale(LoopHeartbeatPathFor(pid), loopStaleLimit, ref loopLastSeen, ref loopProgressUtc, out double loopAge))
                {
                    AppLog.Warn($"守护进程监测循环心跳超时（{loopAge:F0} 秒未更新，阈值 {(int)loopStaleLimit.TotalSeconds} 秒）");
                    return 2;
                }
            }
        }
    }

    private static bool IsHeartbeatStale(string path, TimeSpan limit, ref DateTime lastSeen, ref DateTime progressUtc, out double ageSeconds)
    {
        DateTime mtime = DateTime.MinValue;
        try { if (File.Exists(path)) mtime = File.GetLastWriteTimeUtc(path); } catch { }

        if (progressUtc == DateTime.MinValue)
        {
            progressUtc = mtime != DateTime.MinValue ? mtime : DateTime.UtcNow;
            lastSeen = mtime;
        }
        else if (mtime > lastSeen)
        {
            lastSeen = mtime;
            progressUtc = mtime;
        }

        ageSeconds = (DateTime.UtcNow - progressUtc).TotalSeconds;
        return ageSeconds > limit.TotalSeconds;
    }

    private static bool IsGracefulSignaled(int pid, EventWaitHandle? ownedEventHandle = null)
    {
        try
        {
            if (ownedEventHandle is not null)
            {
                if (ownedEventHandle.WaitOne(0))
                    return true;
            }
            else
            {
                using var ev = EventWaitHandle.OpenExisting(GracefulExitEventName(pid));
                if (ev.WaitOne(0))
                    return true;
            }
        }
        catch { }

        try
        {
            return File.Exists(GracefulMarkerPathFor(pid));
        }
        catch
        {
            return false;
        }
    }

    private static void CleanupHeartbeatFiles(int pid)
    {
        foreach (var p in new[] { UiHeartbeatPathFor(pid), LoopHeartbeatPathFor(pid), UiHeartbeatPathFor(pid) + ".tmp", LoopHeartbeatPathFor(pid) + ".tmp", GracefulMarkerPathFor(pid) })
        {
            try { if (File.Exists(p)) File.Delete(p); } catch { }
        }
    }

    private static void ForceTerminate(int pid)
    {
        try
        {
            IntPtr h = OpenProcess(ProcessTerminate, false, pid);
            if (h == IntPtr.Zero)
                return;
            try
            {
                TerminateProcess(h, 0xE002);
            }
            finally
            {
                CloseHandle(h);
            }
            try
            {
                using var p = Process.GetProcessById(pid);
                p.WaitForExit(8000);
            }
            catch { }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"守护进程强制结束卡死进程失败：{ex.Message}");
        }
    }

    private static void CleanupOverlaysBestEffort(int cdpPort)
    {
        if (cdpPort <= 0)
            return;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            Task cleanup = CdpClient.CleanupOverlaysAsync(cdpPort, cts.Token);
            Task.WhenAny(cleanup, Task.Delay(TimeSpan.FromSeconds(4), CancellationToken.None)).GetAwaiter().GetResult();
            AppLog.Info("守护进程已尝试清理 Steam 页面内残留的悬浮窗");
        }
        catch (Exception ex)
        {
            AppLog.Warn($"守护进程清理悬浮窗时跳过：{ex.Message}");
        }
    }

    private static bool IsProcessRunning(int pid)
    {
        if (pid <= 0) return false;
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch { return false; }
    }

    private static bool CanRestartWithinLimit(out TimeSpan backoff)
    {
        backoff = TimeSpan.FromSeconds(2);
        try
        {
            using var gate = new Mutex(false, @"Local\SteamRelink.RestartHistoryGate");
            bool entered = false;
            try { entered = gate.WaitOne(5000); } catch (AbandonedMutexException) { entered = true; }
            try
            {
                var times = new List<long>();
                if (File.Exists(RestartHistoryPath))
                {
                    string json = File.ReadAllText(RestartHistoryPath);
                    times = JsonSerializer.Deserialize<List<long>>(json) ?? new List<long>();
                }

                DateTime cutoff = DateTime.UtcNow - MaxRestartsWindow;
                times.RemoveAll(t => new DateTime(t, DateTimeKind.Utc) < cutoff);
                if (times.Count >= MaxRestartsInWindow)
                {
                    File.WriteAllText(RestartHistoryPath, JsonSerializer.Serialize(times));
                    return false;
                }

                DateTime fiveMinAgo = DateTime.UtcNow - TimeSpan.FromMinutes(5);
                int recentCount = times.Count(t => new DateTime(t, DateTimeKind.Utc) > fiveMinAgo);
                if (recentCount >= 2)
                    backoff = TimeSpan.FromSeconds(20);
                else if (recentCount == 1)
                    backoff = TimeSpan.FromSeconds(5);

                times.Add(DateTime.UtcNow.Ticks);
                File.WriteAllText(RestartHistoryPath, JsonSerializer.Serialize(times));
                return true;
            }
            finally
            {
                if (entered)
                {
                    try { gate.ReleaseMutex(); } catch { }
                }
            }
        }
        catch
        {
            return true; // If rate-history storage fails, still recover user once.
        }
    }

    #region Native & COM interop

    private const uint SynchronizeAccess = 0x00100000;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint ProcessTerminate = 0x0001;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    #endregion
}

/// <summary>
/// Starts a process outside any caller-owned Windows Job Object (such as an automation sandbox Job)
/// by invoking WMI Win32_Process.Create through WmiPrvSE. Uses pure reflection IDispatch late binding
/// so it needs neither Microsoft.CSharp dynamic nor any extra NuGet package.
/// </summary>
internal static class WmiProcessLauncher
{
    public static bool TryCreate(string commandLine, string? workingDirectory, out int processId)
    {
        processId = 0;
        object? locator = null, svc = null, cls = null, methods = null, createMethod = null, inSpec = null, inParams = null, outParams = null;
        try
        {
            Type? locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if (locatorType is null)
                return false;

            locator = Activator.CreateInstance(locatorType);
            if (locator is null)
                return false;

            svc = locatorType.InvokeMember("ConnectServer", BindingFlags.InvokeMethod, null, locator, new object?[] { ".", "root\\cimv2" });
            if (svc is null)
                return false;

            cls = svc.GetType().InvokeMember("Get", BindingFlags.InvokeMethod, null, svc, new object?[] { "Win32_Process" });
            if (cls is null)
                return false;

            methods = cls.GetType().InvokeMember("Methods_", BindingFlags.GetProperty, null, cls, null);
            createMethod = methods?.GetType().InvokeMember("Item", BindingFlags.InvokeMethod, null, methods, new object?[] { "Create" });
            inSpec = createMethod?.GetType().InvokeMember("InParameters", BindingFlags.GetProperty, null, createMethod, null);
            inParams = inSpec?.GetType().InvokeMember("SpawnInstance_", BindingFlags.InvokeMethod, null, inSpec, Array.Empty<object?>());
            if (inParams is null)
                return false;

            inParams.GetType().InvokeMember("CommandLine", BindingFlags.SetProperty, null, inParams, new object?[] { commandLine });
            if (!string.IsNullOrWhiteSpace(workingDirectory))
                inParams.GetType().InvokeMember("CurrentDirectory", BindingFlags.SetProperty, null, inParams, new object?[] { workingDirectory });

            outParams = svc.GetType().InvokeMember("ExecMethod", BindingFlags.InvokeMethod, null, svc, new object?[] { "Win32_Process", "Create", inParams, null });
            if (outParams is null)
                return false;

            int returnValue = Convert.ToInt32(outParams.GetType().InvokeMember("ReturnValue", BindingFlags.GetProperty, null, outParams, null), CultureInfo.InvariantCulture);
            if (returnValue != 0)
            {
                AppLog.Warn($"WMI Win32_Process.Create 返回失败码 {returnValue}：{commandLine}");
                return false;
            }

            object? pidObj = outParams.GetType().InvokeMember("ProcessId", BindingFlags.GetProperty, null, outParams, null);
            processId = Convert.ToInt32(pidObj, CultureInfo.InvariantCulture);
            return processId > 0;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"WMI 独立进程启动异常：{ex.Message}");
            return false;
        }
        finally
        {
            ReleaseComSafe(outParams);
            ReleaseComSafe(inParams);
            ReleaseComSafe(inSpec);
            ReleaseComSafe(createMethod);
            ReleaseComSafe(methods);
            ReleaseComSafe(cls);
            ReleaseComSafe(svc);
            ReleaseComSafe(locator);
        }
    }

    private static void ReleaseComSafe(object? comObject)
    {
        try
        {
            if (comObject is not null && Marshal.IsComObject(comObject))
                Marshal.FinalReleaseComObject(comObject);
        }
        catch { }
    }
}
