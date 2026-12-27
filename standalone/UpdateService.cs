using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SteamRelink;

internal enum UpdateCheckState
{
    Idle = 0,
    UpToDate = 1,
    Available = 2,
    Downloading = 3,
    Failed = 4,
}

/// <summary>
/// Background GitHub latest-release checker and one-click self-updater.
/// Banner visibility / dismissal is bound to a specific release tag (DismissedUpdateVersion),
/// so dismissing one version never hides a newer release.
/// </summary>
internal static class UpdateService
{
    public const string LatestApiUrl = "https://api.github.com/repos/Luoxuchan/SteamRelink/releases/latest";
    public const string ManualDownloadUrl = "https://github.com/Luoxuchan/SteamRelink/releases/latest";
    public const string UpdateButtonIdleText = "一键更新";
    public const string UpdateButtonManualText = "手动更新";
    public const string FailureSubText = "一键更新失败，可手动下载更新";

    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan PeriodicCheckInterval = TimeSpan.FromHours(4);
    private static readonly TimeSpan SettingsReopenMinCheckGap = TimeSpan.FromMinutes(30);

    private static readonly SemaphoreSlim CheckGate = new(1, 1);
    private static readonly SemaphoreSlim DownloadGate = new(1, 1);
    private static int _backgroundStarted;
    private static int _downloadingFlag;
    private static string _downloadUrl = "";
    private static long _expectedSize;
    private static string _expectedSha256 = "";
    private static DateTime _lastCheckUtc = DateTime.MinValue;

    public static UpdateCheckState State { get; private set; } = UpdateCheckState.Idle;
    public static string LatestTag { get; private set; } = "";
    public static int LatestBuild { get; private set; }
    public static int CurrentBuild => int.TryParse(BuildInfo.BuildNumber, out var b) ? b : 0;

    /// <summary>Raised (possibly on a thread-pool thread) whenever State or LatestTag changes.</summary>
    public static event Action? StateChanged;

    // Internal hooks only used by automated tests (null in normal execution).
    internal static HttpMessageHandler? HttpHandlerOverrideForTests = null;
    internal static Action<string>? OpenUrlHookForTests = null;
    internal static Func<bool>? SkipExitHookForTests = null;

    public static bool IsBannerState =>
        State is UpdateCheckState.Available or UpdateCheckState.Downloading or UpdateCheckState.Failed;

    public static bool ShouldShowBanner(AppSettings settings)
    {
        if (!IsBannerState || string.IsNullOrEmpty(LatestTag))
            return false;
        return !string.Equals(settings.DismissedUpdateVersion, LatestTag, StringComparison.OrdinalIgnoreCase);
    }

    public static void StartBackgroundChecks()
    {
        if (Interlocked.Exchange(ref _backgroundStarted, 1) != 0)
            return;
        _ = Task.Run(async () =>
        {
            // Delay first check slightly so startup Steam prompts / CDP probes settle first.
            try { await Task.Delay(TimeSpan.FromSeconds(5)); } catch { }
            while (true)
            {
                try { await CheckAsync(); } catch (Exception ex) { AppLog.Warn("后台检查更新异常：" + ex.Message); }
                try { await Task.Delay(PeriodicCheckInterval); } catch { break; }
            }
        });
    }

    public static void RequestCheckOnSettingsOpen()
    {
        if (DateTime.UtcNow - _lastCheckUtc < SettingsReopenMinCheckGap)
            return;
        _ = Task.Run(async () =>
        {
            try { await CheckAsync(); } catch (Exception ex) { AppLog.Warn("打开设置触发检查更新异常：" + ex.Message); }
        });
    }

    public static async Task<bool> CheckAsync(bool force = false, CancellationToken ct = default)
    {
        if (Volatile.Read(ref _downloadingFlag) == 1)
            return false;
        await CheckGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _downloadingFlag) == 1)
                return false;

            var prevState = State;
            string prevTag = LatestTag;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(CheckTimeout);

            using var req = new HttpRequestMessage(HttpMethod.Get, LatestApiUrl);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            req.Headers.UserAgent.Add(new ProductInfoHeaderValue("SteamRelink-Updater", BuildInfo.BuildNumber));
            req.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };

            using var resp = await CreateHttpClient().SendAsync(req, HttpCompletionOption.ResponseContentRead, cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                AppLog.Warn($"检查更新失败：GitHub API 返回 HTTP {(int)resp.StatusCode}（保留当前状态 {prevState}）");
                return false;
            }

            var json = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string tag = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() ?? "" : "";
            string body = root.TryGetProperty("body", out var bodyEl) && bodyEl.ValueKind == JsonValueKind.String ? bodyEl.GetString() ?? "" : "";
            int build = ParseBuildFromTag(tag);
            if (string.IsNullOrWhiteSpace(tag) || build <= 0)
            {
                AppLog.Warn("检查更新失败：无法解析 release tag_name=" + tag);
                return false;
            }

            string? assetUrl = null;
            long assetSize = 0;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    string name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    if (name.Equals("SteamRelink.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        assetUrl = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                        assetSize = a.TryGetProperty("size", out var sz) && sz.TryGetInt64(out var szVal) ? szVal : 0;
                        break;
                    }
                }
            }
            if (string.IsNullOrWhiteSpace(assetUrl))
                assetUrl = $"https://github.com/Luoxuchan/SteamRelink/releases/download/{Uri.EscapeDataString(tag)}/SteamRelink.exe";

            _lastCheckUtc = DateTime.UtcNow;
            LatestTag = tag;
            LatestBuild = build;
            _downloadUrl = assetUrl!;
            _expectedSize = assetSize;
            _expectedSha256 = ParseSha256FromBody(body);

            if (build > CurrentBuild)
            {
                // Keep DismissedUpdateVersion filter in UI; state itself always reflects availability.
                if (State != UpdateCheckState.Downloading)
                    State = UpdateCheckState.Available;
                AppLog.Info($"检查更新：发现新版本 {tag}（当前构建 {CurrentBuild}）");
                RaiseStateChanged();
                return true;
            }

            State = UpdateCheckState.UpToDate;
            AppLog.Info($"检查更新：当前已是最新（远端 {tag}，本地构建 {CurrentBuild}）");
            RaiseStateChanged();
            return true;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            AppLog.Warn($"检查更新超时（{CheckTimeout.TotalSeconds:0} 秒）：未能连接 GitHub");
            return false;
        }
        catch (Exception ex)
        {
            AppLog.Warn("检查更新异常（网络或解析失败）：" + ex.Message);
            return false;
        }
        finally
        {
            CheckGate.Release();
        }
    }

    /// <summary>
    /// Downloads the release EXE, verifies size/SHA-256, launches the downloaded binary in
    /// --apply-update mode, then exits the current process via onExitRequested. On any failure
    /// enters Failed state (banner shows failure text and [手动更新] button).
    /// </summary>
    public static async Task<bool> DownloadAndApplyAsync(Action onExitRequested, CancellationToken ct = default)
    {
        if (Volatile.Read(ref _downloadingFlag) != 0 || State == UpdateCheckState.Downloading)
            return false;
        if (string.IsNullOrEmpty(_downloadUrl))
        {
            State = UpdateCheckState.Failed;
            RaiseStateChanged();
            return false;
        }

        await DownloadGate.WaitAsync(ct).ConfigureAwait(false);
        if (Interlocked.Exchange(ref _downloadingFlag, 1) == 1)
        {
            DownloadGate.Release();
            return false;
        }

        try
        {
            State = UpdateCheckState.Downloading;
            RaiseStateChanged();
            AppLog.Info($"开始一键更新：下载 {LatestTag} 安装包（{_downloadUrl}）");

            string dir = Path.Combine(Path.GetTempPath(), "SteamRelink-Update");
            Directory.CreateDirectory(dir);
            string finalExe = Path.Combine(dir, $"SteamRelink-{SanitizeFileName(LatestTag)}.exe");
            string partFile = finalExe + ".part";
            try { if (File.Exists(partFile)) File.Delete(partFile); } catch { }

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(DownloadTimeout);
            using (var req = new HttpRequestMessage(HttpMethod.Get, _downloadUrl))
            {
                req.Headers.UserAgent.Add(new ProductInfoHeaderValue("SteamRelink-Updater", BuildInfo.BuildNumber));
                using var resp = await CreateHttpClient().SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    AppLog.Warn($"一键更新失败：下载返回 HTTP {(int)resp.StatusCode}");
                    State = UpdateCheckState.Failed;
                    RaiseStateChanged();
                    return false;
                }
                long total = resp.Content.Headers.ContentLength ?? 0;
                await using var input = await resp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
                await using (var output = new FileStream(partFile, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                {
                    await input.CopyToAsync(output, 81920, cts.Token).ConfigureAwait(false);
                }
                if (total > 0)
                    _expectedSize = total;
            }

            var fi = new FileInfo(partFile);
            if (!fi.Exists || fi.Length < 5_000_000 || (_expectedSize > 0 && fi.Length != _expectedSize))
            {
                AppLog.Warn($"一键更新失败：下载文件大小异常（{fi.Length} B，预期 {_expectedSize} B）");
                try { File.Delete(partFile); } catch { }
                State = UpdateCheckState.Failed;
                RaiseStateChanged();
                return false;
            }

            string? expectedHash = _expectedSha256;
            if (!string.IsNullOrEmpty(expectedHash))
            {
                await using var fs = File.OpenRead(partFile);
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, cts.Token).ConfigureAwait(false));
                if (!hash.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
                {
                    AppLog.Warn($"一键更新失败：SHA-256 校验不符（实得 {hash}，预期 {expectedHash}）");
                    try { File.Delete(partFile); } catch { }
                    State = UpdateCheckState.Failed;
                    RaiseStateChanged();
                    return false;
                }
            }

            File.Move(partFile, finalExe, overwrite: true);
            AppLog.Info($"更新包下载并校验完成：{finalExe}（{fi.Length} B），启动替换器并退出当前实例");

            string targetExe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? "";
            if (string.IsNullOrWhiteSpace(targetExe))
                throw new InvalidOperationException("无法获取当前 EXE 路径");

            if (SkipExitHookForTests is not null && SkipExitHookForTests())
            {
                // Test mode: download verified, stop before replacing binaries / exiting.
                State = UpdateCheckState.Available;
                RaiseStateChanged();
                return true;
            }

            var psi = new ProcessStartInfo(finalExe)
            {
                UseShellExecute = false,
                WorkingDirectory = dir,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("--apply-update");
            psi.ArgumentList.Add(Environment.ProcessId.ToString());
            psi.ArgumentList.Add(finalExe);
            psi.ArgumentList.Add(targetExe);
            Process.Start(psi);

            // Let the UI show a brief confirmation and then exit cleanly (stops monitor, removes overlays).
            _ = Task.Run(async () =>
            {
                await Task.Delay(250).ConfigureAwait(false);
                try { onExitRequested(); } catch (Exception ex) { AppLog.Error("一键更新退出当前实例异常：" + ex.Message); }
            });
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("一键更新失败：" + ex.Message);
            State = UpdateCheckState.Failed;
            RaiseStateChanged();
            return false;
        }
        finally
        {
            Interlocked.Exchange(ref _downloadingFlag, 0);
            DownloadGate.Release();
        }
    }

    public static void OpenManualDownloadPage()
    {
        if (OpenUrlHookForTests is not null)
        {
            OpenUrlHookForTests(ManualDownloadUrl);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(ManualDownloadUrl) { UseShellExecute = true });
            AppLog.Info("已打开浏览器手动下载页：" + ManualDownloadUrl);
        }
        catch (Exception ex)
        {
            AppLog.Warn("打开手动下载页失败：" + ex.Message);
        }
    }

    /// <summary>
    /// Runs as a separate short-lived process (launched from the freshly downloaded EXE in %TEMP%):
    /// waits for the old process to exit, atomically moves the new binary next to the target and
    /// replaces the target EXE, then restarts it in --tray mode.
    /// </summary>
    public static int RunApplyUpdateMode(string[] args)
    {
        int flagIdx = Array.FindIndex(args, a => a.Equals("--apply-update", StringComparison.OrdinalIgnoreCase));
        if (flagIdx < 0 || flagIdx + 3 >= args.Length)
            return 2;

        if (!int.TryParse(args[flagIdx + 1], out int parentPid))
            return 2;
        string sourceExe = Path.GetFullPath(args[flagIdx + 2]);
        string targetExe = Path.GetFullPath(args[flagIdx + 3]);
        string errorFile = Path.Combine(AppLog.LogDirectory, "update-replace-error.txt");
        string? lastError = null;

        try { AppLog.Info($"[自更新] 替换进程已启动：pid={Environment.ProcessId}，等待旧进程 {parentPid} 退出"); } catch { }

        // 1) Wait until old process exits (max 60s).
        var waitDeadline = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < waitDeadline)
        {
            try
            {
                using var p = Process.GetProcessById(parentPid);
                if (p.HasExited) break;
            }
            catch (ArgumentException)
            {
                break; // process no longer exists
            }
            catch
            {
                break;
            }
            Thread.Sleep(200);
        }
        Thread.Sleep(1500); // allow image section & file handles to be released

        // 2) Stage beside target on the same volume, then atomically rename over target.
        string staged = Path.Combine(Path.GetDirectoryName(targetExe) ?? Path.GetTempPath(), $".SteamRelink.{Guid.NewGuid():N}.tmp");
        bool replaced = false;
        try
        {
            long expectedLen = new FileInfo(sourceExe).Length;
            for (int attempt = 1; attempt <= 20 && !replaced; attempt++)
            {
                try
                {
                    File.Copy(sourceExe, staged, overwrite: true);
                    File.Move(staged, targetExe, overwrite: true);
                    if (new FileInfo(targetExe).Length == expectedLen)
                    {
                        replaced = true;
                        AppLog.Info($"[自更新] 已替换目标 EXE：{targetExe}");
                    }
                }
                catch (Exception ex)
                {
                    lastError = ex.Message;
                    AppLog.Warn($"[自更新] 第 {attempt} 次替换尝试失败：{ex.Message}");
                    Thread.Sleep(600);
                }
            }
        }
        finally
        {
            try { if (File.Exists(staged)) File.Delete(staged); } catch { }
        }

        // 3) Relaunch target (either new binary or surviving old binary) so tray is never lost.
        try
        {
            Process.Start(new ProcessStartInfo(targetExe, "--tray")
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(targetExe) ?? "",
            });
        }
        catch (Exception ex)
        {
            AppLog.Error("[自更新] 重启目标 EXE 失败：" + ex.Message);
        }

        if (!replaced)
        {
            try
            {
                Directory.CreateDirectory(AppLog.LogDirectory);
                File.WriteAllText(errorFile, lastError ?? "unknown");
            }
            catch { }
            AppLog.Error("[自更新] 文件替换最终失败，已保留原版本并重启。原因：" + lastError);
            return 1;
        }

        try { if (File.Exists(errorFile)) File.Delete(errorFile); } catch { }
        return 0;
    }

    private static readonly HttpClient DefaultHttpClient = new(new HttpClientHandler())
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    private static HttpClient CreateHttpClient() => HttpHandlerOverrideForTests is null
        ? DefaultHttpClient
        : new HttpClient(HttpHandlerOverrideForTests, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };

    internal static int ParseBuildFromTag(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return 0;
        var matches = Regex.Matches(tag, @"\d+");
        if (matches.Count == 0) return 0;
        return int.TryParse(matches[matches.Count - 1].Value, out var n) ? n : 0;
    }

    private static string ParseSha256FromBody(string body)
    {
        if (string.IsNullOrEmpty(body)) return "";
        var m = Regex.Match(body, @"SHA-256[：:]\s*`?([0-9A-Fa-f]{64})`?", RegexOptions.IgnoreCase);
        if (m.Success) return m.Groups[1].Value.ToUpperInvariant();
        var m2 = Regex.Match(body, @"\b[0-9A-Fa-f]{64}\b");
        return m2.Success ? m2.Value.ToUpperInvariant() : "";
    }

    private static string SanitizeFileName(string s)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
        return s;
    }

    private static void RaiseStateChanged()
    {
        try { StateChanged?.Invoke(); } catch { }
    }
}
