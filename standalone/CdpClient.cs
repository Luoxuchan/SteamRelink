using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace SteamRelink;

internal enum ProbeState
{
    /// <summary>CDP endpoint reachable and the SharedJSContext target is available.</summary>
    Ready,
    /// <summary>Steam's debug port is open but the SharedJSContext page is not listed yet.</summary>
    WaitingForUi,
    /// <summary>Nothing is listening on the debug port (or it is not Steam).</summary>
    NoEndpoint,
}

internal sealed record ReconnectResult(
    bool Ok,
    bool Reconnect,
    bool GoOnline,
    bool Friends,
    bool FriendsManager,
    IReadOnlyList<string> Errors);

internal sealed record CdpTarget(string Title, string Type, string Url, string WebSocketUrl);

internal sealed record ConnectionStatus(
    bool Ok,
    bool Connected,
    bool LoggedOn,
    bool Failed,
    string? Error)
{
    public bool Online => Ok && Connected && LoggedOn;
}

internal static class CdpClient
{
    public const int DefaultPort = 8080;

    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>
    /// Runs inside Steam's SharedJSContext. Calls Steam's own reconnect entry points:
    ///   - SteamClient.User.Reconnect()  (same call as the login error dialog's Retry button)
    ///   - SteamClient.User.GoOnline()   (no-op when already online; restores online state otherwise)
    ///   - g_FriendsUIApp.Reconnect()    (reconnects the friends/chat UI's shared connection)
    ///   - WebLogonManager.ReconnectNow() (older/standalone friends UI builds where it exists)
    /// </summary>
    private const string ReconnectScript = """
(()=>{const r={ok:false,reconnect:false,goOnline:false,friends:false,friendsManager:false,errors:[]};
try{const u=(typeof SteamClient!=="undefined")&&SteamClient&&SteamClient.User;if(u&&typeof u.Reconnect==="function"){u.Reconnect();r.reconnect=true}if(u&&typeof u.GoOnline==="function"){u.GoOnline();r.goOnline=true}r.ok=r.reconnect||r.goOnline;if(!r.ok)r.errors.push("SteamClient.User.Reconnect/GoOnline unavailable")}catch(e){r.errors.push("steam: "+e)}
try{if(typeof g_FriendsUIApp!=="undefined"&&g_FriendsUIApp){if(typeof g_FriendsUIApp.Reconnect==="function"){Promise.resolve(g_FriendsUIApp.Reconnect()).catch(()=>{});r.friends=true}const cm=g_FriendsUIApp.m_CMInterface;if(cm&&typeof cm.Connect==="function"&&!cm.m_bConnected){try{cm.Connect()}catch(_){}}}}catch(e){r.errors.push("friends: "+e)}
try{const wm=(typeof g_FriendsUIApp!=="undefined")&&g_FriendsUIApp&&g_FriendsUIApp.m_DesktopApp&&g_FriendsUIApp.m_DesktopApp.WebLogonManager;if(wm&&typeof wm.ReconnectNow==="function"){wm.ReconnectNow();r.friends=true;r.friendsManager=true}}catch(e){r.errors.push("friends-manager: "+e)}
return r})()
""";

    private const string StatusScript = """
(()=>{try{const a=(typeof g_FriendsUIApp!=="undefined")&&g_FriendsUIApp;const c=a&&a.m_CMInterface;if(!c)return JSON.stringify({ok:false,error:"m_CMInterface unavailable"});return JSON.stringify({ok:true,connected:!!c.m_bConnected,loggedOn:!!c.m_bLoggedOn,failed:!!c.m_bConnectionFailed})}catch(e){return JSON.stringify({ok:false,error:String(e)})}})()
""";

    // Non-suspending proxy discovery refresh: nudges Steam's network stack to re-read WinHTTP
    // proxy settings without test_os_suspend (which disconnects CM and consumes reconnect tokens).
    private const string ForceRefreshProxyScript = """
(()=>{try{const n=(typeof SteamClient!=="undefined")&&SteamClient&&SteamClient.System&&SteamClient.System.Network;if(!n||typeof n.ForceRefresh!=="function")return JSON.stringify({ok:false,error:"ForceRefresh unavailable"});const p=n.ForceRefresh();if(p&&typeof p.catch==="function")p.catch(()=>{});return JSON.stringify({ok:true})}catch(e){return JSON.stringify({ok:false,error:String(e)})}})()
""";

    public static async Task<ProbeState> ProbeAsync(int port, CancellationToken cancellationToken = default)
    {
        var (endpointOk, targets) = await FetchTargetsAsync(port, 1200, cancellationToken).ConfigureAwait(false);
        if (!endpointOk)
            return ProbeState.NoEndpoint;
        return FindSharedTarget(targets) is null ? ProbeState.WaitingForUi : ProbeState.Ready;
    }

    /// <summary>
    /// Single HTTP round-trip to list CDP page targets. Reusing one list per tick avoids hammering
    /// CEF's HTTP debug endpoint 4 times per tick (probe + status + main overlay + friends overlay).
    /// </summary>
    public static async Task<(bool EndpointOk, List<CdpTarget> Targets)> FetchTargetsAsync(int port, int timeoutMs, CancellationToken cancellationToken)
    {
        var result = new List<CdpTarget>();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromMilliseconds(timeoutMs));
            using var response = await Http.GetAsync($"http://127.0.0.1:{port}/json/list", cts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return (false, result);

            var json = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return (false, result);

            foreach (var element in doc.RootElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object)
                    continue;
                var title = element.TryGetProperty("title", out var titleEl) ? titleEl.GetString() ?? string.Empty : string.Empty;
                var type = element.TryGetProperty("type", out var typeEl) ? typeEl.GetString() ?? string.Empty : string.Empty;
                var url = element.TryGetProperty("url", out var urlEl) ? urlEl.GetString() ?? string.Empty : string.Empty;
                var ws = element.TryGetProperty("webSocketDebuggerUrl", out var wsEl) ? wsEl.GetString() ?? string.Empty : string.Empty;
                if (type != "page" || string.IsNullOrEmpty(ws))
                    continue;
                result.Add(new CdpTarget(title, type, url, ws));
            }
            return (true, result);
        }
        catch
        {
            return (false, result);
        }
    }

    private static async Task<List<CdpTarget>> GetPageTargetsAsync(int port, int timeoutMs, CancellationToken cancellationToken)
    {
        var (_, targets) = await FetchTargetsAsync(port, timeoutMs, cancellationToken).ConfigureAwait(false);
        return targets;
    }

    public static CdpTarget? FindSharedTarget(IReadOnlyList<CdpTarget> targets) =>
        targets.FirstOrDefault(t => t.Title == "SharedJSContext")
        ?? targets.FirstOrDefault(t => t.Title.Contains("SharedJSContext", StringComparison.OrdinalIgnoreCase))
        ?? targets.FirstOrDefault(t => t.Url.Contains("steamloopback.host/index.html", StringComparison.OrdinalIgnoreCase)
                                      && t.Url.Contains("IN_CLIENT=true", StringComparison.OrdinalIgnoreCase));

    public static CdpTarget? FindMainTarget(IReadOnlyList<CdpTarget> targets) =>
        targets.FirstOrDefault(t => t.Title == "Steam" && t.Url.Contains("createflags=274", StringComparison.OrdinalIgnoreCase))
        ?? targets.FirstOrDefault(t => t.Title == "Steam")
        ?? targets.FirstOrDefault(t => t.Url.Contains("createflags=274", StringComparison.OrdinalIgnoreCase));

    public static CdpTarget? FindFriendsTarget(IReadOnlyList<CdpTarget> targets) =>
        targets.FirstOrDefault(t => t.Title is "好友列表" or "Friends List" && t.Url.Contains("createflags=18", StringComparison.OrdinalIgnoreCase))
        ?? targets.FirstOrDefault(t => t.Title == "好友列表")
        ?? targets.FirstOrDefault(t => t.Title.Equals("Friends List", StringComparison.OrdinalIgnoreCase))
        ?? targets.FirstOrDefault(t => t.Url.Contains("createflags=18", StringComparison.OrdinalIgnoreCase));

    private static async Task<CdpTarget?> FindSharedTargetAsync(int port, CancellationToken cancellationToken)
    {
        var targets = await GetPageTargetsAsync(port, 1200, cancellationToken).ConfigureAwait(false);
        return FindSharedTarget(targets);
    }

    private static async Task<CdpTarget?> FindMainTargetAsync(int port, CancellationToken cancellationToken)
    {
        var targets = await GetPageTargetsAsync(port, 1200, cancellationToken).ConfigureAwait(false);
        return FindMainTarget(targets);
    }

    private static async Task<CdpTarget?> FindFriendsTargetAsync(int port, CancellationToken cancellationToken)
    {
        var targets = await GetPageTargetsAsync(port, 1200, cancellationToken).ConfigureAwait(false);
        return FindFriendsTarget(targets);
    }

    public static async Task<string?> EvaluateOnTargetAsync(CdpTarget target, string expression, int timeoutMs, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(target.WebSocketUrl, UriKind.Absolute, out var wsUri))
            return null;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeoutMs);
        var token = timeoutCts.Token;

        using var ws = new ClientWebSocket();
        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        try
        {
            await ws.ConnectAsync(wsUri, token).ConfigureAwait(false);

            var payload = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["id"] = 1,
                ["method"] = "Runtime.evaluate",
                ["params"] = new Dictionary<string, object?>
                {
                    ["expression"] = expression,
                    ["returnByValue"] = true,
                    ["awaitPromise"] = false,
                },
            });

            await ws.SendAsync(Encoding.UTF8.GetBytes(payload), WebSocketMessageType.Text, endOfMessage: true, token).ConfigureAwait(false);

            var buffer = new byte[16 * 1024];
            using var message = new MemoryStream();
            while (true)
            {
                message.SetLength(0);
                WebSocketReceiveResult received;
                do
                {
                    received = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), token).ConfigureAwait(false);
                    if (received.MessageType == WebSocketMessageType.Close)
                        throw new InvalidOperationException("Steam 调试连接已被关闭。");
                    message.Write(buffer, 0, received.Count);
                }
                while (!received.EndOfMessage);

                if (received.MessageType != WebSocketMessageType.Text)
                    continue;

                using var doc = JsonDocument.Parse(message.ToArray());
                var root = doc.RootElement;
                if (!root.TryGetProperty("id", out var idEl) || !idEl.TryGetInt32(out var id) || id != 1)
                    continue;

                if (root.TryGetProperty("error", out var rpcError))
                {
                    var rpcMessage = rpcError.TryGetProperty("message", out var msgEl) ? msgEl.GetString() : rpcError.GetRawText();
                    throw new InvalidOperationException("CDP 错误：" + rpcMessage);
                }

                if (!root.TryGetProperty("result", out var resultEl))
                    throw new InvalidOperationException("CDP 响应缺少 result 字段。");

                if (resultEl.TryGetProperty("exceptionDetails", out var exception))
                    throw new InvalidOperationException("Steam 界面内脚本执行异常：" + exception.GetRawText());

                string? value = null;
                if (resultEl.TryGetProperty("result", out var remoteObject)
                    && remoteObject.TryGetProperty("value", out var valueEl))
                {
                    value = valueEl.ValueKind == JsonValueKind.String ? valueEl.GetString() : valueEl.GetRawText();
                }

                return value;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"Steam 调试脚本执行超时（{timeoutMs} ms）。");
        }
        finally
        {
            // Do not block on the WebSocket close handshake (was up to 500ms per call); abort the socket.
            try { ws.Abort(); } catch { }
        }
    }

    public static async Task<ConnectionStatus?> GetConnectionStatusAsync(int port, CancellationToken cancellationToken = default)
    {
        try
        {
            var target = await FindSharedTargetAsync(port, cancellationToken).ConfigureAwait(false);
            return target is null ? null : await GetConnectionStatusAsync(target, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    public static async Task<ConnectionStatus?> GetConnectionStatusAsync(CdpTarget sharedTarget, CancellationToken cancellationToken = default)
    {
        try
        {
            var raw = await EvaluateOnTargetAsync(sharedTarget, StatusScript, 1500, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrEmpty(raw))
                return null;

            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;

            static bool Bool(JsonElement obj, string name) =>
                obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.True;

            var ok = Bool(root, "ok");
            var error = root.TryGetProperty("error", out var errEl) ? errEl.GetString() : null;
            return new ConnectionStatus(ok, Bool(root, "connected"), Bool(root, "loggedOn"), Bool(root, "failed"), error);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Injects or updates the reconnect overlay in a Steam page. Returns true when the page was updated.</summary>
    public static async Task<bool> SyncOverlayAsync(int port, string variant, string script, CancellationToken cancellationToken = default)
    {
        try
        {
            var target = variant == OverlayScripts.FriendsVariant
                ? await FindFriendsTargetAsync(port, cancellationToken).ConfigureAwait(false)
                : await FindMainTargetAsync(port, cancellationToken).ConfigureAwait(false);
            return await SyncOverlayOnTargetAsync(target, script, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
    }

    public static async Task<bool> SyncOverlayOnTargetAsync(CdpTarget? target, string script, CancellationToken cancellationToken = default)
    {
        try
        {
            if (target is null)
                return false;

            var raw = await EvaluateOnTargetAsync(target, script, 1500, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrEmpty(raw))
                return false;

            using var doc = JsonDocument.Parse(raw);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                   && doc.RootElement.TryGetProperty("ok", out var okEl)
                   && okEl.ValueKind == JsonValueKind.True;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Best effort: removes the injected overlays when SteamRelink exits.</summary>
    public static async Task CleanupOverlaysAsync(int port, CancellationToken cancellationToken = default)
    {
        foreach (var variant in new[] { OverlayScripts.MainVariant, OverlayScripts.FriendsVariant })
        {
            try
            {
                var target = variant == OverlayScripts.FriendsVariant
                    ? await FindFriendsTargetAsync(port, cancellationToken).ConfigureAwait(false)
                    : await FindMainTargetAsync(port, cancellationToken).ConfigureAwait(false);
                if (target is not null)
                    await EvaluateOnTargetAsync(target, OverlayScripts.Cleanup, 800, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // Best effort only.
            }
        }
    }

    private static bool IsScriptOk(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
            return false;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                   && doc.RootElement.TryGetProperty("ok", out var okEl)
                   && okEl.ValueKind == JsonValueKind.True;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Non-suspending refresh used inside ProxyRepairService's short (~2.4s) probe window.
    /// Never calls test_os_suspend/test_resume, so a healthy CM session is not dropped.
    /// </summary>
    public static async Task<bool> RefreshProxyCacheAsync(int port, CancellationToken cancellationToken = default)
    {
        await ForceRefreshProxyAsync(port, cancellationToken).ConfigureAwait(false);
        await Task.Delay(1050, cancellationToken).ConfigureAwait(false);
        await ForceRefreshProxyAsync(port, cancellationToken).ConfigureAwait(false);
        await Task.Delay(1050, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>Calls SteamClient.System.Network.ForceRefresh() (no CM disconnect, no login dialog).</summary>
    public static async Task<bool> ForceRefreshProxyAsync(int port, CancellationToken cancellationToken = default)
    {
        try
        {
            var target = await FindSharedTargetAsync(port, cancellationToken).ConfigureAwait(false);
            if (target is null)
                return false;
            var raw = await EvaluateOnTargetAsync(target, ForceRefreshProxyScript, 2500, cancellationToken).ConfigureAwait(false);
            return IsScriptOk(raw);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLog.Warn("ForceRefresh 调用异常：" + ex.Message);
            return false;
        }
    }

    public static async Task<ReconnectResult> ReconnectAsync(int port, CancellationToken cancellationToken = default)
    {
        var target = await FindSharedTargetAsync(port, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("没有找到 Steam 的 SharedJSContext 调试目标。请确认 Steam 已带 -cef-enable-debugging 参数启动。");

        var raw = await EvaluateOnTargetAsync(target, ReconnectScript, 5500, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Steam 界面返回了空结果。");

        using var doc = JsonDocument.Parse(raw);
        var value = doc.RootElement;
        if (value.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Steam 界面返回了无法识别的结果。");

        static bool Bool(JsonElement obj, string name) =>
            obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.True;

        var errors = new List<string>();
        if (value.TryGetProperty("errors", out var errorsEl) && errorsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in errorsEl.EnumerateArray())
                errors.Add(item.GetString() ?? item.GetRawText());
        }

        var reconnect = Bool(value, "reconnect");
        var ok = Bool(value, "ok") || reconnect;
        return new ReconnectResult(
            ok,
            reconnect,
            Bool(value, "goOnline"),
            Bool(value, "friends"),
            Bool(value, "friendsManager"),
            errors);
    }
}