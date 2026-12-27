using System.Text.Json;
using System.Text.Json.Serialization;

namespace SteamRelink;

internal enum OverlayDisplayMode
{
    WhenDisconnected = 0,
    Never = 1,
    Always = 2,
}

internal enum TrayIconStyle
{
    Classic = 0,
    Mono = 1,
    Neon = 2,
    Signal = 3,
}

internal enum OverlayIconStyle
{
    Yagi = 0,
    Lightning = 1,
    Refresh = 2,
}

internal sealed class AppSettings
{
    public bool AutoReconnect { get; set; } = true;

    /// <summary>Retry interval (seconds) after a failed automatic reconnect attempt.</summary>
    public int AutoReconnectPeriodSeconds { get; set; } = 30;

    /// <summary>Overlay display mode for the Steam main window: Never / WhenDisconnected / Always.</summary>
    public OverlayDisplayMode MainOverlayMode { get; set; } = OverlayDisplayMode.WhenDisconnected;

    /// <summary>Overlay display mode for the Friends List window: Never / WhenDisconnected / Always.</summary>
    public OverlayDisplayMode FriendsOverlayMode { get; set; } = OverlayDisplayMode.Always;

    /// <summary>Hide the notification-area icon. Only allowed while at least one overlay stays visible permanently.</summary>
    public bool HideTrayIcon { get; set; } = false;

    public TrayIconStyle TrayIconStyle { get; set; } = TrayIconStyle.Classic;

    /// <summary>Icon style used by the in-Steam overlay buttons (both main window and Friends List).</summary>
    public OverlayIconStyle OverlayIconStyle { get; set; } = OverlayIconStyle.Yagi;

    // Master switch + per-event switches
    public bool NotificationsEnabled { get; set; } = true;
    public bool NotifyOnStartup { get; set; } = true;
    public bool NotifyOnDisconnect { get; set; } = true;
    public bool NotifyOnAutoReconnectSuccess { get; set; } = true;
    public bool NotifyOnAutoReconnectFailure { get; set; } = false;
    public bool NotifyOnManualReconnectResult { get; set; } = true;

    /// <summary>Whether the user clicked "不再提醒" on the top Steam startup-integration banner.</summary>
    public bool DismissIntegrationBanner { get; set; } = false;

    /// <summary>Release tag (e.g. v1.0.1012) for which the user clicked "不再提醒此版本" on the update banner.</summary>
    public string DismissedUpdateVersion { get; set; } = "";

    public static IReadOnlyList<int> PeriodOptions { get; } = new[] { 15, 30, 60, 120, 300 };

    public static string FilePath => Path.Combine(AppLog.LogDirectory, "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>The tray icon may be hidden while at least one of the two overlays stays visible permanently.</summary>
    public static bool OverlayAllowsHideTray(OverlayDisplayMode mainMode, OverlayDisplayMode friendsMode) =>
        mainMode == OverlayDisplayMode.Always || friendsMode == OverlayDisplayMode.Always;

    public int NormalizedPeriod() => PeriodOptions.Contains(AutoReconnectPeriodSeconds) ? AutoReconnectPeriodSeconds : 30;

    public static string PeriodLabel(int seconds) =>
        seconds >= 60 && seconds % 60 == 0 ? $"{seconds / 60} 分钟" : $"{seconds} 秒";

    public static string OverlayModeText(OverlayDisplayMode mode) => mode switch
    {
        OverlayDisplayMode.Never => "永不显示",
        OverlayDisplayMode.Always => "常驻显示",
        _ => "断联时显示",
    };

    public static string OverlayModeShortText(OverlayDisplayMode mode) => mode switch
    {
        OverlayDisplayMode.Never => "永不",
        OverlayDisplayMode.Always => "常驻",
        _ => "断联",
    };

    [JsonIgnore]
    public bool CanHideTray => OverlayAllowsHideTray(MainOverlayMode, FriendsOverlayMode);

    [JsonIgnore]
    public string MainOverlayModeLabel => OverlayModeText(MainOverlayMode);

    [JsonIgnore]
    public string FriendsOverlayModeLabel => OverlayModeText(FriendsOverlayMode);

    [JsonIgnore]
    public string OverlayModeLabel => $"主界面 {MainOverlayModeLabel} / 好友界面 {FriendsOverlayModeLabel}";

    [JsonIgnore]
    public string TrayIconStyleLabel => TrayIconStyle switch
    {
        TrayIconStyle.Mono => "极简徽章",
        TrayIconStyle.Neon => "霓虹光环",
        TrayIconStyle.Signal => "信号徽章",
        _ => "经典",
    };

    [JsonIgnore]
    public string OverlayIconStyleLabel => OverlayIconStyle switch
    {
        OverlayIconStyle.Lightning => "闪电",
        OverlayIconStyle.Refresh => "刷新按钮",
        _ => "八木天线",
    };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                {
                    ApplyLegacyOverlayMode(json, loaded);
                    if (!PeriodOptions.Contains(loaded.AutoReconnectPeriodSeconds))
                        loaded.AutoReconnectPeriodSeconds = 30;
                    if (!IsOverlayModeDefined(loaded.MainOverlayMode))
                        loaded.MainOverlayMode = OverlayDisplayMode.WhenDisconnected;
                    if (!IsOverlayModeDefined(loaded.FriendsOverlayMode))
                        loaded.FriendsOverlayMode = OverlayDisplayMode.Always;
                    if (!Enum.IsDefined(loaded.TrayIconStyle))
                        loaded.TrayIconStyle = TrayIconStyle.Classic;
                    if (!Enum.IsDefined(loaded.OverlayIconStyle))
                        loaded.OverlayIconStyle = OverlayIconStyle.Yagi;
                    if (loaded.HideTrayIcon && !OverlayAllowsHideTray(loaded.MainOverlayMode, loaded.FriendsOverlayMode))
                        loaded.HideTrayIcon = false;
                    return loaded;
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("读取设置失败，使用默认设置：" + ex.Message);
        }
        return new AppSettings();
    }

    private static bool IsOverlayModeDefined(OverlayDisplayMode mode) =>
        mode is OverlayDisplayMode.Never or OverlayDisplayMode.WhenDisconnected or OverlayDisplayMode.Always;

    /// <summary>
    /// Builds 1001/1002 stored a single OverlayMode for both windows. Migrate it to the two
    /// independent per-window modes when the new properties are not present in the JSON yet.
    /// </summary>
    private static void ApplyLegacyOverlayMode(string json, AppSettings loaded)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return;
            if (TryGetPropertyIgnoreCase(root, "MainOverlayMode", out _)
                || TryGetPropertyIgnoreCase(root, "FriendsOverlayMode", out _))
                return;
            if (!TryGetPropertyIgnoreCase(root, "OverlayMode", out var legacy) || legacy.ValueKind != JsonValueKind.String)
                return;

            var text = legacy.GetString() ?? string.Empty;
            if (text.Equals("Never", StringComparison.OrdinalIgnoreCase))
            {
                loaded.MainOverlayMode = OverlayDisplayMode.Never;
                loaded.FriendsOverlayMode = OverlayDisplayMode.Never;
            }
            else if (text.Equals("Always", StringComparison.OrdinalIgnoreCase))
            {
                loaded.MainOverlayMode = OverlayDisplayMode.Always;
                loaded.FriendsOverlayMode = OverlayDisplayMode.Always;
            }
            else if (text.Equals("FriendsOnlyAlways", StringComparison.OrdinalIgnoreCase))
            {
                loaded.MainOverlayMode = OverlayDisplayMode.WhenDisconnected;
                loaded.FriendsOverlayMode = OverlayDisplayMode.Always;
            }
            else if (text.Equals("WhenDisconnected", StringComparison.OrdinalIgnoreCase))
            {
                loaded.MainOverlayMode = OverlayDisplayMode.WhenDisconnected;
                loaded.FriendsOverlayMode = OverlayDisplayMode.WhenDisconnected;
            }
        }
        catch (JsonException)
        {
            // Ignore legacy inspection failures; validation below falls back to defaults.
        }
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var property in obj.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    public bool Save()
    {
        try
        {
            Directory.CreateDirectory(AppLog.LogDirectory);
            var json = JsonSerializer.Serialize(this, JsonOptions);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, FilePath, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("保存设置失败：" + ex.Message);
            return false;
        }
    }
}