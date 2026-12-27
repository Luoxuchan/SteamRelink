using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SteamRelink;

internal sealed record IntegrationStatus(
    bool SteamRunConfigured,
    int TotalShortcuts,
    int ConfiguredShortcuts,
    bool HasSteamRunEntry,
    bool FullyConfigured)
{
    public bool AnyConfigured => SteamRunConfigured || ConfiguredShortcuts > 0 || FullyConfigured;

    public string Summary
    {
        get
        {
            if (!AnyConfigured)
                return "未启用";
            var parts = new List<string>();
            if (SteamRunConfigured) parts.Add("启动项");
            if (ConfiguredShortcuts > 0) parts.Add($"{ConfiguredShortcuts} 个快捷方式");
            return parts.Count > 0 ? "已启用（" + string.Join(" + ", parts) + "）" : "未启用";
        }
    }
}

internal sealed record IntegrationPreview(IReadOnlyList<string> Lines);

internal sealed record IntegrationReport(bool Ok, IReadOnlyList<string> Lines);

/// <summary>
/// Optional "Steam startup integration": makes Steam itself start with -cef-enable-debugging
/// by appending the flag to the existing HKCU Run Steam entry and to Steam shortcuts.
/// (Whether SteamRelink itself starts with Windows is managed separately by AutoStartManager.)
/// </summary>
internal static class StartupIntegration
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string DebugFlag = SteamLauncher.DebugFlag;

    private static readonly Regex DebugFlagRegex = new(@"(^|\s)-cef-enable-debugging(?=\s|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private sealed record RunEntry(string Hive, string Name, string Value, RegistryValueKind Kind, bool Writable);

    private sealed record ShortcutEntry(string Path, string Target, string Arguments);

    // ---------- argument helpers ----------

    public static bool HasDebugFlag(string? arguments) =>
        !string.IsNullOrEmpty(arguments) && DebugFlagRegex.IsMatch(arguments);

    public static string AddDebugFlag(string? arguments)
    {
        var current = arguments ?? string.Empty;
        if (HasDebugFlag(current))
            return current;
        return string.IsNullOrWhiteSpace(current) ? DebugFlag : current.TrimEnd() + " " + DebugFlag;
    }

    public static string RemoveDebugFlag(string? arguments)
    {
        if (string.IsNullOrEmpty(arguments))
            return string.Empty;
        return DebugFlagRegex.Replace(arguments, string.Empty).Trim();
    }

    // ---------- discovery ----------

    private static List<RunEntry> GetSteamRunEntries()
    {
        var entries = new List<RunEntry>();

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            if (key is not null)
            {
                foreach (var name in key.GetValueNames())
                {
                    if (key.GetValue(name) is not string value || !LooksLikeSteamClientLaunch(value))
                        continue;
                    var kind = RegistryValueKind.String;
                    try { kind = key.GetValueKind(name); } catch { }
                    entries.Add(new RunEntry("HKCU", name, value, kind, Writable: true));
                }
            }
        }
        catch
        {
            // Ignore unreadable registry keys.
        }

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(RunKeyPath);
            if (key is not null)
            {
                foreach (var name in key.GetValueNames())
                {
                    if (key.GetValue(name) is not string value || !LooksLikeSteamClientLaunch(value))
                        continue;
                    entries.Add(new RunEntry("HKLM", name, value, RegistryValueKind.String, Writable: false));
                }
            }
        }
        catch
        {
            // Ignore unreadable registry keys.
        }

        return entries;
    }

    private static bool LooksLikeSteamClientLaunch(string value) =>
        value.Contains("steam.exe", StringComparison.OrdinalIgnoreCase)
        && !value.Contains("steam://", StringComparison.OrdinalIgnoreCase);

    private static object? CreateShell(out dynamic? shell)
    {
        shell = null;
        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType is null)
            return null;
        try
        {
            shell = Activator.CreateInstance(shellType);
            return shell;
        }
        catch
        {
            shell = null;
            return null;
        }
    }

    private static ShortcutEntry? ReadShortcut(string path)
    {
        dynamic? shell = null;
        try
        {
            CreateShell(out shell);
            if (shell is null)
                return null;
            dynamic lnk = shell.CreateShortcut(path);
            try
            {
                string target = lnk.TargetPath ?? string.Empty;
                string args = lnk.Arguments ?? string.Empty;
                return new ShortcutEntry(path, target, args);
            }
            finally
            {
                try { Marshal.FinalReleaseComObject(lnk); } catch { }
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            if (shell is not null)
            {
                try { Marshal.FinalReleaseComObject(shell); } catch { }
            }
        }
    }

    private static bool WriteShortcutArguments(string path, string newArguments)
    {
        dynamic? shell = null;
        try
        {
            CreateShell(out shell);
            if (shell is null)
                return false;
            dynamic lnk = shell.CreateShortcut(path);
            try
            {
                lnk.Arguments = newArguments;
                lnk.Save();
                return true;
            }
            finally
            {
                try { Marshal.FinalReleaseComObject(lnk); } catch { }
            }
        }
        catch
        {
            return false;
        }
        finally
        {
            if (shell is not null)
            {
                try { Marshal.FinalReleaseComObject(shell); } catch { }
            }
        }
    }

    private static List<ShortcutEntry> FindSteamShortcuts()
    {
        var directories = new List<string>();
        void Add(Environment.SpecialFolder folder)
        {
            var path = Environment.GetFolderPath(folder);
            if (!string.IsNullOrEmpty(path) && Directory.Exists(path))
                directories.Add(path);
        }

        Add(Environment.SpecialFolder.CommonDesktopDirectory);
        Add(Environment.SpecialFolder.DesktopDirectory);
        Add(Environment.SpecialFolder.CommonPrograms);
        Add(Environment.SpecialFolder.Programs);

        var pinned = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
        if (Directory.Exists(pinned))
            directories.Add(pinned);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new List<ShortcutEntry>();
        foreach (var directory in directories.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(directory, "*.lnk", SearchOption.AllDirectories);
            }
            catch
            {
                continue;
            }

            foreach (var file in files)
            {
                var fileName = Path.GetFileName(file);
                if (!fileName.Contains("steam", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!seen.Add(file))
                    continue;

                var shortcut = ReadShortcut(file);
                if (shortcut is null)
                    continue;
                if (!string.Equals(Path.GetFileName(shortcut.Target), "steam.exe", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (shortcut.Arguments.Contains("steam://", StringComparison.OrdinalIgnoreCase))
                    continue;
                results.Add(shortcut);
            }
        }

        return results;
    }

    // ---------- status / preview / apply / revert ----------

    public static IntegrationStatus GetStatus()
    {
        var runEntries = GetSteamRunEntries();
        var shortcuts = FindSteamShortcuts();

        var steamRunConfigured = runEntries.Count > 0 && runEntries.All(e => HasDebugFlag(e.Value));
        var configuredShortcuts = shortcuts.Count(s => HasDebugFlag(s.Arguments));
        var allShortcutsConfigured = shortcuts.Count > 0 && configuredShortcuts == shortcuts.Count;
        var allRunsConfigured = runEntries.Count > 0 && runEntries.All(e => HasDebugFlag(e.Value));
        var fullyConfigured = allRunsConfigured && allShortcutsConfigured;

        return new IntegrationStatus(
            steamRunConfigured,
            shortcuts.Count,
            configuredShortcuts,
            runEntries.Count > 0,
            fullyConfigured);
    }

    public static IntegrationPreview GetPreview()
    {
        var lines = new List<string>();
        var runEntries = GetSteamRunEntries();
        var shortcuts = FindSteamShortcuts();

        if (runEntries.Count == 0)
            lines.Add("· 未找到 Steam 的注册表启动项（HKCU\\...\\Run\\Steam）");
        foreach (var entry in runEntries)
        {
            if (HasDebugFlag(entry.Value))
                lines.Add($"· 启动项（{entry.Hive} Run\\{entry.Name}）：已带参数，无需修改");
            else if (entry.Writable)
                lines.Add($"· 启动项（{entry.Hive} Run\\{entry.Name}）：追加 {DebugFlag}");
            else
                lines.Add($"· 启动项（{entry.Hive} Run\\{entry.Name}）：需要管理员权限，未自动修改");
        }

        if (shortcuts.Count == 0)
            lines.Add("· 未找到指向 steam.exe 的桌面 / 开始菜单快捷方式");
        foreach (var shortcut in shortcuts)
        {
            if (HasDebugFlag(shortcut.Arguments))
                lines.Add($"· 快捷方式：已带参数（{shortcut.Path}）");
            else
                lines.Add($"· 快捷方式：追加 {DebugFlag}（{shortcut.Path}）");
        }

        return new IntegrationPreview(lines);
    }

    public static IntegrationReport Apply()
    {
        var lines = new List<string>();
        var ok = true;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is not null)
            {
                foreach (var entry in GetSteamRunEntries().Where(e => e.Writable))
                {
                    if (HasDebugFlag(entry.Value))
                    {
                        lines.Add($"启动项 {entry.Name}：已带参数，跳过");
                        continue;
                    }
                    var updated = AddDebugFlag(entry.Value);
                    key.SetValue(entry.Name, updated, entry.Kind);
                    lines.Add($"已修改启动项 {entry.Name}：{updated}");
                }
            }
            else
            {
                ok = false;
                lines.Add("无法打开 HKCU Run 注册表键，启动项未修改");
            }
        }
        catch (Exception ex)
        {
            ok = false;
            lines.Add("修改注册表启动项失败：" + ex.Message);
        }

        foreach (var shortcut in FindSteamShortcuts())
        {
            if (HasDebugFlag(shortcut.Arguments))
                continue;
            var updated = AddDebugFlag(shortcut.Arguments);
            if (WriteShortcutArguments(shortcut.Path, updated))
                lines.Add($"已修改快捷方式：{shortcut.Path}");
            else
            {
                ok = false;
                lines.Add($"修改快捷方式失败：{shortcut.Path}");
            }
        }

        return new IntegrationReport(ok, lines);
    }

    public static IntegrationReport Revert()
    {
        var lines = new List<string>();
        var ok = true;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is null)
            {
                lines.Add("无法打开 HKCU Run 注册表键");
                ok = false;
            }
            else
            {
                foreach (var entry in GetSteamRunEntries().Where(e => e.Writable))
                {
                    if (!HasDebugFlag(entry.Value))
                        continue;
                    var updated = RemoveDebugFlag(entry.Value);
                    if (string.IsNullOrWhiteSpace(updated))
                        key.DeleteValue(entry.Name, throwOnMissingValue: false);
                    else
                        key.SetValue(entry.Name, updated, entry.Kind);
                    lines.Add($"已还原启动项 {entry.Name}：{(string.IsNullOrWhiteSpace(updated) ? "(已删除)" : updated)}");
                }
            }
        }
        catch (Exception ex)
        {
            ok = false;
            lines.Add("还原注册表启动项失败：" + ex.Message);
        }

        foreach (var shortcut in FindSteamShortcuts())
        {
            if (!HasDebugFlag(shortcut.Arguments))
                continue;
            var updated = RemoveDebugFlag(shortcut.Arguments);
            if (WriteShortcutArguments(shortcut.Path, updated))
                lines.Add($"已还原快捷方式：{shortcut.Path}");
            else
            {
                ok = false;
                lines.Add($"还原快捷方式失败：{shortcut.Path}");
            }
        }

        return new IntegrationReport(ok, lines);
    }
}