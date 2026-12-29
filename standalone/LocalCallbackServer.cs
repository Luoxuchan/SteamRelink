using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace SteamRelink;

/// <summary>
/// Tiny loopback-only HTTP listener that receives clicks from the in-Steam overlay buttons.
/// Bound to 127.0.0.1 on an ephemeral port and protected by a per-session random token.
/// </summary>
internal sealed class LocalCallbackServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private bool _disposed;

    public int Port { get; }
    public string Token { get; }

    public event Action? ReconnectRequested;

    public event Action? MenuRequested;

    public LocalCallbackServer()
    {
        Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = Task.Run(AcceptLoopAsync);
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
            }
            catch
            {
                break;
            }
            _ = Task.Run(() => HandleClientAsync(client));
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                using var stream = client.GetStream();
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(2));

                var buffer = new byte[4096];
                var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), timeoutCts.Token).ConfigureAwait(false);
                if (read <= 0)
                    return;

                var text = Encoding.ASCII.GetString(buffer, 0, read);
                var requestLine = text.Split("\r\n", 2, StringSplitOptions.None)[0];
                var parts = requestLine.Split(' ');
                var target = parts.Length > 1 ? parts[1] : string.Empty;

                var healthRequested = target == "/health?token=" + Token;
                var reconnectRequested = target == "/reconnect?token=" + Token;
                var menuRequested = target == "/menu?token=" + Token;
                var authorized = healthRequested || reconnectRequested || menuRequested;
                var status = !authorized ? "404 Not Found" : healthRequested ? "200 OK" : "204 No Content";
                var body = healthRequested ? "ok" : authorized ? string.Empty : "not found";
                var response =
                    $"HTTP/1.1 {status}\r\n" +
                    "Access-Control-Allow-Origin: *\r\n" +
                    "Cache-Control: no-store\r\n" +
                    $"Content-Length: {body.Length}\r\n" +
                    "Connection: close\r\n\r\n" + body;

                await stream.WriteAsync(Encoding.ASCII.GetBytes(response), timeoutCts.Token).ConfigureAwait(false);

                if (authorized)
                {
                    try
                    {
                        if (reconnectRequested)
                            ReconnectRequested?.Invoke();
                        else if (menuRequested)
                            MenuRequested?.Invoke();
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn("回调处理异常：" + ex.Message);
                    }
                }
            }
            catch
            {
                // Ignore malformed / aborted requests.
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try { _cts.Cancel(); } catch { }
        try { _listener.Stop(); } catch { }
        _cts.Dispose();
    }
}