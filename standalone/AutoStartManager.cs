using System.Diagnostics;
using Microsoft.Win32;

namespace SteamRelink;

/// <summary>
/// Controls whether SteamRelink itself starts with Windows. Because SteamRelink runs with
/// requireAdministrator, a plain HKCU Run entry would be skipped by Explorer at logon; we therefore
/// register a Scheduled Task (ONLOGON, RunLevel Highest). Falls back to HKCU Run when task creation
/// is unavailable (e.g. non-elevated context).
/// </summary>
internal static class AutoStartManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "SteamRelink";
    private const string TaskName = "SteamRelink";

    public static bool IsEnabled()
    {
        if (QueryScheduledTask(out var exists))
            return exists;
        return IsLegacyRunEnabled();
    }

    public static bool SetEnabled(bool enabled, out string error)
    {
        error = string.Empty;
        try
        {
            if (enabled)
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exe))
                {
                    error = "无法获取当前程序路径";
                    return false;
                }

                if (CreateScheduledTask(exe, out var taskError))
                {
                    // Remove legacy Run value so we do not run twice at logon.
                    DeleteLegacyRun();
                    return true;
                }

                // Fallback to Run key (may not auto-elevate unless UAC auto-approval applies).
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
                if (key is null)
                {
                    error = "无法创建计划任务（" + taskError + "）且无法打开注册表启动项";
                    return false;
                }
                key.SetValue(ValueName, $"\"{exe}\" --tray", RegistryValueKind.String);
                AppLog.Warn("开机启动已回退为 HKCU Run 项：" + taskError);
                return true;
            }
            else
            {
                DeleteScheduledTask();
                DeleteLegacyRun();
                return true;
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Migrates a legacy HKCU Run entry (which Windows skips for requireAdministrator apps)
    /// into an ONLOGON Highest Scheduled Task so autostart keeps working under admin mode.
    /// </summary>
    public static void MigrateLegacyRunToTaskIfNeeded()
    {
        try
        {
            if (IsLegacyRunEnabled() && !QueryScheduledTask(out _))
            {
                if (SetEnabled(true, out var err))
                    AppLog.Info("已将旧版 Run 开机启动迁移为计划任务（兼容管理员运行）");
                else
                    AppLog.Warn("开机启动计划任务迁移未完成：" + err);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("迁移开机启动异常：" + ex.Message);
        }
    }

    private static bool IsLegacyRunEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            return key?.GetValue(ValueName) is string value
                   && value.Contains("SteamRelink", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static void DeleteLegacyRun()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            key?.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch (Exception ex)
        {
            AppLog.Warn("清理旧版开机启动 Run 项失败：" + ex.Message);
        }
    }

    private static bool QueryScheduledTask(out bool exists)
    {
        exists = false;
        var (code, output) = RunSchtasks(new[] { "/Query", "/TN", TaskName, "/FO", "LIST" });
        if (code == 0)
        {
            exists = true;
            return true;
        }
        return false;
    }

    private static bool CreateScheduledTask(string exe, out string error)
    {
        var tr = $"\"{exe}\" --tray";
        var (code, output) = RunSchtasks(new[] { "/Create", "/F", "/TN", TaskName, "/SC", "ONLOGON", "/RL", "HIGHEST", "/TR", tr });
        if (code == 0)
        {
            error = string.Empty;
            return true;
        }
        error = output.Trim();
        if (error.Length > 200)
            error = error.Substring(0, 200);
        return false;
    }

    private static void DeleteScheduledTask()
    {
        try { RunSchtasks(new[] { "/Delete", "/F", "/TN", TaskName }); } catch { }
    }

    private static (int ExitCode, string Output) RunSchtasks(string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var a in args)
                psi.ArgumentList.Add(a);

            using var proc = Process.Start(psi);
            if (proc is null)
                return (-1, "无法启动 schtasks.exe");
            var outTask = proc.StandardOutput.ReadToEndAsync();
            var errTask = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(10000))
            {
                try { proc.Kill(); } catch { }
                return (-1, "schtasks 执行超时");
            }
            Task.WaitAll(new[] { outTask, errTask }, 3000);
            var combined = (outTask.IsCompletedSuccessfully ? outTask.Result : string.Empty) + "\n"
                           + (errTask.IsCompletedSuccessfully ? errTask.Result : string.Empty);
            return (proc.ExitCode, combined);
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }
}
