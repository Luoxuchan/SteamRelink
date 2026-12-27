using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SteamRelink;

internal static class SteamLauncher
{
    public const string DebugFlag = "-cef-enable-debugging";

    public static (bool Ok, string Message) StartWithDebugging(string steamExe)
    {
        try
        {
            // SteamRelink itself runs as administrator (requireAdministrator). Launch Steam via an
            // explorer.exe-handled shortcut so Steam runs with the normal (non-elevated) desktop token
            // instead of inheriting administrator rights (which can cause game/UAC issues).
            StartUnelevatedViaExplorer(steamExe, DebugFlag);
            return (true, "已以重连模式启动 Steam，正在等待界面就绪…");
        }
        catch (Exception ex)
        {
            AppLog.Warn("通过 explorer 非提权启动 Steam 失败，回退为直接启动：" + ex.Message);
            try
            {
                Process.Start(new ProcessStartInfo(steamExe, DebugFlag) { UseShellExecute = true });
                return (true, "已以重连模式启动 Steam，正在等待界面就绪…");
            }
            catch (Exception fallbackEx)
            {
                return (false, "无法启动 Steam：" + fallbackEx.Message);
            }
        }
    }

    private static void StartUnelevatedViaExplorer(string steamExe, string arguments)
    {
        var dir = Path.Combine(Path.GetTempPath(), "SteamRelink-launch");
        Directory.CreateDirectory(dir);
        var lnkPath = Path.Combine(dir, "SteamRelinkSteam.lnk");

        var shellType = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new InvalidOperationException("WScript.Shell 不可用");
        dynamic shell = Activator.CreateInstance(shellType)!;
        dynamic lnk = shell.CreateShortcut(lnkPath);
        try
        {
            lnk.TargetPath = steamExe;
            lnk.Arguments = arguments;
            lnk.WorkingDirectory = Path.GetDirectoryName(steamExe) ?? string.Empty;
            lnk.IconLocation = steamExe + ",0";
            lnk.WindowStyle = 1;
            lnk.Save();
        }
        finally
        {
            if (Marshal.IsComObject(lnk)) Marshal.ReleaseComObject(lnk);
            if (Marshal.IsComObject(shell)) Marshal.ReleaseComObject(shell);
        }

        // explorer.exe runs at medium integrity and executes the shortcut's target + arguments
        // under the interactive user's normal token.
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{lnkPath}\"") { UseShellExecute = false });
    }

    /// <summary>
    /// Gracefully shuts Steam down (steam.exe -shutdown) and relaunches it with
    /// -cef-enable-debugging so the local CDP endpoint (127.0.0.1:8080) opens.
    /// </summary>
    public static async Task<(bool Ok, string Message)> RestartWithDebuggingAsync(string steamExe)
    {
        if (SteamDiscovery.IsSteamRunning() || SteamDiscovery.IsWebHelperRunning())
        {
            try
            {
                Process.Start(new ProcessStartInfo(steamExe, "-shutdown")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                });
            }
            catch (Exception ex)
            {
                return (false, "无法发送 Steam 关闭指令：" + ex.Message);
            }

            var deadline = DateTime.UtcNow.AddSeconds(25);
            while (DateTime.UtcNow < deadline && (SteamDiscovery.IsSteamRunning() || SteamDiscovery.IsWebHelperRunning()))
                await Task.Delay(350).ConfigureAwait(false);

            if (SteamDiscovery.IsSteamRunning())
                return (false, "Steam 在 25 秒内没有退出，请手动退出 Steam 后重试。");

            await Task.Delay(800).ConfigureAwait(false);
        }

        var started = StartWithDebugging(steamExe);
        return started.Ok
            ? (true, "已以重连模式重新启动 Steam，正在等待界面就绪…")
            : started;
    }
}
