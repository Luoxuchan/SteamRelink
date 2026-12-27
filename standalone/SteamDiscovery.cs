using Microsoft.Win32;

namespace SteamRelink;

internal static class SteamDiscovery
{
    /// <summary>Locate steam.exe from the registry (same lookup Steam itself uses).</summary>
    public static string? FindSteamExe()
    {
        var candidates = new List<string>();

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (key?.GetValue("SteamExe") is string exe && !string.IsNullOrWhiteSpace(exe))
                candidates.Add(Normalize(exe));
            if (key?.GetValue("SteamPath") is string path && !string.IsNullOrWhiteSpace(path))
                candidates.Add(Path.Combine(Normalize(path), "steam.exe"));
        }
        catch
        {
            // Ignore registry errors and keep looking.
        }

        foreach (var subKey in new[] { @"SOFTWARE\WOW6432Node\Valve\Steam", @"SOFTWARE\Valve\Steam" })
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(subKey);
                if (key?.GetValue("InstallPath") is string path && !string.IsNullOrWhiteSpace(path))
                    candidates.Add(Path.Combine(Normalize(path), "steam.exe"));
            }
            catch
            {
                // Ignore registry errors.
            }
        }

        candidates.Add(@"C:\Program Files (x86)\Steam\steam.exe");
        candidates.Add(@"C:\Program Files\Steam\steam.exe");

        return candidates.FirstOrDefault(c => !string.IsNullOrEmpty(c) && File.Exists(c));
    }

    public static bool IsSteamRunning()
    {
        try
        {
            var processes = System.Diagnostics.Process.GetProcessesByName("steam");
            var running = processes.Length > 0;
            foreach (var process in processes)
                process.Dispose();
            return running;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>How long the main steam.exe process has been running, or null when unknown/not running.</summary>
    public static TimeSpan? GetSteamProcessUptime()
    {
        try
        {
            var processes = System.Diagnostics.Process.GetProcessesByName("steam");
            try
            {
                if (processes.Length == 0)
                    return null;
                return DateTime.Now - processes[0].StartTime;
            }
            finally
            {
                foreach (var process in processes)
                    process.Dispose();
            }
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Identity of the running steam.exe (PID + start time), or empty when not running.</summary>
    public static string GetSteamProcessIdentity()
    {
        try
        {
            var processes = System.Diagnostics.Process.GetProcessesByName("steam");
            try
            {
                if (processes.Length == 0)
                    return string.Empty;
                try
                {
                    return $"{processes[0].Id}:{processes[0].StartTime.ToUniversalTime().Ticks}";
                }
                catch
                {
                    return processes[0].Id.ToString();
                }
            }
            finally
            {
                foreach (var process in processes)
                    process.Dispose();
            }
        }
        catch
        {
            return string.Empty;
        }
    }

    public static bool IsWebHelperRunning()
    {
        try
        {
            var processes = System.Diagnostics.Process.GetProcessesByName("steamwebhelper");
            var running = processes.Length > 0;
            foreach (var process in processes)
                process.Dispose();
            return running;
        }
        catch
        {
            return false;
        }
    }

    private static string Normalize(string path) => path.Replace('/', '\\').Trim().TrimEnd('\\');
}