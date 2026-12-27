using System.Text;
using System.Text.Json;

namespace SteamRelink;

internal static class AppLog
{
    private static readonly object Gate = new();

    public static string LogDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SteamRelink");

    public static string LogPath => Path.Combine(LogDirectory, "SteamRelink.log");

    /// <summary>Raised on whichever thread wrote the line; UI subscribers must marshal.</summary>
    public static event Action<string>? LineWritten;

    static AppLog()
    {
        try
        {
            Directory.CreateDirectory(LogDirectory);
        }
        catch
        {
            // Logging must never crash the app.
        }
    }

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message) => Write("ERROR", message);

    private static void Write(string level, string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] [{level}] {message}";
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(LogDirectory);
                var info = new FileInfo(LogPath);
                if (info.Exists && info.Length > 1024 * 1024)
                {
                    File.Move(LogPath, Path.Combine(LogDirectory, "SteamRelink.prev.log"), overwrite: true);
                }
                File.AppendAllText(
                    LogPath,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}{Environment.NewLine}",
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
            catch
            {
                // Ignore disk errors.
            }
        }

        try
        {
            LineWritten?.Invoke(line);
        }
        catch
        {
            // Subscriber failures must not break logging.
        }
    }

    public static string Serialize(object value) =>
        JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = false });
}