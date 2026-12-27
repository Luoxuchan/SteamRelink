using System.Diagnostics;

namespace SteamRelink;

internal static class SteamLauncher
{
    public const string DebugFlag = "-cef-enable-debugging";

    public static (bool Ok, string Message) StartWithDebugging(string steamExe)
    {
        try
        {
            Process.Start(new ProcessStartInfo(steamExe, DebugFlag) { UseShellExecute = true });
            return (true, "已以重连模式启动 Steam，正在等待界面就绪…");
        }
        catch (Exception ex)
        {
            return (false, "无法启动 Steam：" + ex.Message);
        }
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