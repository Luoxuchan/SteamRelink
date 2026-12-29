using System.Runtime.InteropServices;
using System.Text;

namespace SteamRelink;

internal static class Program
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int dwProcessId);

    private const int AttachParentProcess = -1;

    [STAThread]
    private static int Main(string[] args)
    {
        // Self-update helper mode runs from the freshly downloaded binary and replaces the target EXE.
        // Must run BEFORE single-instance mutex and normal startup tasks.
        if (args.Any(a => a.Equals("--apply-update", StringComparison.OrdinalIgnoreCase)))
            return UpdateService.RunApplyUpdateMode(args);

        if (args.Any(a => a.Equals("--watchdog", StringComparison.OrdinalIgnoreCase)))
            return ProcessGuardian.RunWatchdogMode(args);

        var port = CdpClient.DefaultPort;
        var startInTray = false;
        string? consoleMode = null;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--check-update":
                    consoleMode = "check-update";
                    break;
                case "--port":
                    if (i + 1 < args.Length && int.TryParse(args[++i], out var parsedPort) && parsedPort is > 0 and < 65536)
                        port = parsedPort;
                    break;
                case "--tray":
                    startInTray = true;
                    break;
                case "--status":
                    consoleMode = "status";
                    break;
                case "--reconnect":
                    consoleMode = "reconnect";
                    break;
                case "--restart-debug":
                    consoleMode = "restart-debug";
                    break;
                case "--preview-integration":
                    consoleMode = "preview-integration";
                    break;
                case "--help":
                case "-h":
                case "/?":
                    consoleMode = "help";
                    break;
            }
        }

        ProxyRepairService.RecoverInterruptedRepair();

        if (consoleMode is not null)
            return RunConsoleModeAsync(consoleMode, port).GetAwaiter().GetResult();

        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => AppLog.Error("UI 线程异常：" + e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => AppLog.Error("未处理异常：" + e.ExceptionObject);
        Application.ApplicationExit += (_, _) => ProcessGuardian.MarkGracefulExit();

        using var mutex = new Mutex(initiallyOwned: true, name: @"Local\SteamRelink.SingleInstance", createdNew: out var createdNew);
        using var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\SteamRelink.ShowWindow");
        if (!createdNew)
        {
            // Another instance is already running: ask it to show its settings window and exit.
            try { showEvent.Set(); } catch { }
            return 0;
        }

        using var context = new TrayAppContext(port, startInTray, showEvent);
        Application.Run(context);
        ProcessGuardian.MarkGracefulExit();
        ProxyRepairService.Shutdown();
        AppLog.Info("SteamRelink 已退出");
        return 0;
    }

    private static async Task<int> RunConsoleModeAsync(string mode, int port)
    {
        try { AttachConsole(AttachParentProcess); } catch { }
        try { Console.OutputEncoding = Encoding.UTF8; } catch { }

        try
        {
            switch (mode)
            {
                case "help":
                    Write($"SteamRelink 独立版（构建版本 {BuildInfo.BuildNumber}）— 不重启 Steam 触发重连（托盘常驻 + 自动回连）");
                    Write("用法:");
                    Write("  SteamRelink.exe                 启动托盘程序（无主界面，默认主界面断联时显示悬浮窗、好友界面常驻显示）");
                    Write("  SteamRelink.exe --tray          同上（供开机启动使用）");
                    Write("  SteamRelink.exe --port 8080     指定 Steam 调试端口（默认 8080）");
                    Write("  SteamRelink.exe --status        检测状态与连接状态（退出码：0 就绪 / 1 等待界面 / 2 未运行 / 3 Steam 运行但未带调试参数）");
                    Write("  SteamRelink.exe --reconnect     立即执行一次重新连接（退出码 0 成功）");
                    Write("  SteamRelink.exe --restart-debug 以 -cef-enable-debugging 重启 Steam 并等待就绪（会关闭运行中的游戏）");
                    Write("  SteamRelink.exe --preview-integration  仅预览启动集成会改哪些项，不写入");
                    Write("  SteamRelink.exe --check-update  立即检查 GitHub 最新版本并输出结果");
                    Write("说明:");
                    Write("  1) 启动时会先检测 Steam：若未运行或未带 -cef-enable-debugging，会弹窗说明，明确确认后才重启/启动 Steam。");
                    Write("  2) 关闭设置窗口不会退出程序；请通过托盘右键菜单或 Steam 悬浮窗右键菜单“退出 SteamRelink”退出。");
                    Write("  3) 悬浮窗按窗口分别设置（Steam 主界面 / 好友界面）：永不显示 / 断联时显示 / 常驻显示；默认主界面断联时显示、好友界面常驻显示；右键悬浮窗可打开与托盘相同的菜单。");
                    return 0;

                case "status":
                {
                    var probe = await CdpClient.ProbeAsync(port);
                    var running = SteamDiscovery.IsSteamRunning();
                    ConnectionStatus? conn = probe == ProbeState.Ready ? await CdpClient.GetConnectionStatusAsync(port) : null;
                    var connText = conn is null
                        ? "unknown"
                        : $"ok={conn.Ok},online={conn.Online},connected={conn.Connected},loggedOn={conn.LoggedOn},failed={conn.Failed}";
                    var text = $"probe={probe} steamRunning={running} port={port} connection={connText}";
                    Write("[SteamRelink] status: " + text);
                    AppLog.Info("CLI --status: " + text);
                    return probe switch
                    {
                        ProbeState.Ready => 0,
                        ProbeState.WaitingForUi => 1,
                        _ => running ? 3 : 2,
                    };
                }

                case "reconnect":
                {
                    try
                    {
                        var proxyRepair = await ProxyRepairService.TryRepairAsync(port, requireStaleProxyEvidence: false, CancellationToken.None, forceAfterProxySwitch: true);
                        if (proxyRepair.Attempted)
                            Write($"[SteamRelink] proxy: repaired={proxyRepair.Repaired} contentRefreshed={proxyRepair.ContentCacheRefreshed} message={proxyRepair.Message}");
                        var result = await CdpClient.ReconnectAsync(port);
                        var contentRefreshed = proxyRepair.ContentCacheRefreshed;
                        var text = $"ok={result.Ok} reconnect={result.Reconnect} goOnline={result.GoOnline} friends={result.Friends} friendsManager={result.FriendsManager} proxyRepaired={proxyRepair.Repaired} contentRefreshed={contentRefreshed} errors=[{string.Join("; ", result.Errors)}]";
                        Write("[SteamRelink] reconnect: " + text);
                        AppLog.Info("CLI --reconnect: " + text);
                        return result.Ok ? 0 : 1;
                    }
                    catch (Exception ex)
                    {
                        Write("[SteamRelink] reconnect failed: " + ex.Message);
                        AppLog.Error("CLI --reconnect 失败：" + ex.Message);
                        return 1;
                    }
                }

                case "restart-debug":
                {
                    var exe = SteamDiscovery.FindSteamExe();
                    if (exe is null)
                    {
                        Write("[SteamRelink] 未找到 steam.exe");
                        AppLog.Error("CLI --restart-debug: 未找到 steam.exe");
                        return 1;
                    }
                    var (ok, message) = await SteamLauncher.RestartWithDebuggingAsync(exe);
                    Write("[SteamRelink] " + message);
                    AppLog.Info("CLI --restart-debug: " + message);
                    if (!ok)
                        return 1;

                    var deadline = DateTime.UtcNow.AddSeconds(70);
                    while (DateTime.UtcNow < deadline)
                    {
                        var probe = await CdpClient.ProbeAsync(port);
                        if (probe == ProbeState.Ready)
                        {
                            Write("[SteamRelink] Steam 界面已就绪");
                            AppLog.Info("CLI --restart-debug: Steam 界面已就绪");
                            return 0;
                        }
                        await Task.Delay(1000);
                    }

                    Write("[SteamRelink] 等待 Steam 界面就绪超时");
                    AppLog.Error("CLI --restart-debug: 等待 Steam 界面就绪超时");
                    return 1;
                }

                case "check-update":
                {
                    bool ok = await UpdateService.CheckAsync(force: true);
                    string msg = $"ok={ok} state={UpdateService.State} currentBuild={UpdateService.CurrentBuild} latestTag={UpdateService.LatestTag} latestBuild={UpdateService.LatestBuild}";
                    Write("[SteamRelink] update: " + msg);
                    AppLog.Info("CLI --check-update: " + msg);
                    return ok ? 0 : 1;
                }

                case "preview-integration":
                {
                    var preview = StartupIntegration.GetPreview();
                    var status = StartupIntegration.GetStatus();
                    Write("[SteamRelink] 启动集成状态：" + status.Summary);
                    AppLog.Info("CLI --preview-integration: status=" + status.Summary);
                    foreach (var line in preview.Lines)
                    {
                        Write(line);
                        AppLog.Info("  " + line);
                    }
                    return 0;
                }

                default:
                    return 0;
            }
        }
        catch (Exception ex)
        {
            AppLog.Error($"CLI --{mode} 异常：" + ex);
            Write("[SteamRelink] error: " + ex.Message);
            return 1;
        }
    }

    private static void Write(string text)
    {
        try { Console.WriteLine(text); } catch { }
    }
}