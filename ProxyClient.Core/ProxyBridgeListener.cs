using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ProxyClient.Core;

public sealed class ProxyBridgeListener : IAsyncDisposable
{
    private readonly string _listenHost;
    private readonly int _listenPort;
    private readonly string _proxyHost;
    private readonly int _proxyPort;
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Task> _acceptTasks = new();
    private readonly ConcurrentDictionary<Guid, TcpClient> _activeSessions = new();
    private readonly ConcurrentDictionary<Guid, Task> _activeClientTasks = new();
    private TcpListener? _listener;

    public ProxyBridgeListener(string listenHost, int listenPort, string proxyHost, int proxyPort)
    {
        _listenHost = listenHost;
        _listenPort = listenPort;
        _proxyHost = proxyHost;
        _proxyPort = proxyPort;
    }

    public int ListenPort => _listener?.LocalEndpoint is IPEndPoint endpoint ? endpoint.Port : _listenPort;

    public IReadOnlyCollection<Guid> ActiveSessions => _activeSessions.Keys.ToArray();

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _cts.Token);
        _listener = new TcpListener(IPAddress.Parse(_listenHost), _listenPort);
        _listener.Start();

        _acceptTasks.Add(Task.Run(async () =>
        {
            while (!linked.Token.IsCancellationRequested)
            {
                TcpClient? client = null;

                try
                {
                    client = await _listener.AcceptTcpClientAsync(linked.Token).ConfigureAwait(false);
                    var sessionId = Guid.NewGuid();
                    _activeSessions[sessionId] = client;

                    var clientTask = Task.Run(() => HandleClientAsync(sessionId, client, linked.Token), linked.Token);
                    _activeClientTasks[sessionId] = clientTask;

                    _ = clientTask.ContinueWith(_ =>
                    {
                        _activeClientTasks.TryRemove(sessionId, out _);
                        _activeSessions.TryRemove(sessionId, out var closingClient);
                        closingClient?.Dispose();
                    }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception)
                {
                    client?.Dispose();
                }
            }
        }, linked.Token));
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        _cts.Cancel();
        _listener?.Stop();

        foreach (var client in _activeSessions.Values)
        {
            try
            {
                client.Close();
            }
            catch
            {
                // ignore socket shutdown failures during listener teardown.
            }
        }

        _activeSessions.Clear();

        var acceptTasks = _acceptTasks.ToArray();
        _acceptTasks.Clear();
        if (acceptTasks.Length > 0)
        {
            try
            {
                await Task.WhenAll(acceptTasks).WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // expected during shutdown.
            }
            catch (AggregateException ex) when (ex.InnerExceptions.All(i => i is OperationCanceledException))
            {
                // expected during shutdown.
            }
        }

        var activeClientTasks = _activeClientTasks.Values.ToArray();
        _activeClientTasks.Clear();
        if (activeClientTasks.Length > 0)
        {
            try
            {
                await Task.WhenAll(activeClientTasks).WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // expected during shutdown.
            }
            catch (AggregateException ex) when (ex.InnerExceptions.All(i => i is OperationCanceledException || i is ObjectDisposedException))
            {
                // expected during shutdown.
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _cts.Dispose();
    }

    private async Task HandleClientAsync(Guid sessionId, TcpClient client, CancellationToken cancellationToken)
    {
        using var clientStream = client.GetStream();

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var requestBytes = await ReadHttpRequestAsync(clientStream, cancellationToken).ConfigureAwait(false);
                if (requestBytes.Length == 0)
                {
                    break;
                }

                var requestText = Encoding.ASCII.GetString(requestBytes);
                if (string.IsNullOrWhiteSpace(requestText))
                {
                    break;
                }

                var isConnectRequest = requestText.Contains("CONNECT", StringComparison.OrdinalIgnoreCase);
                var proxyClient = new TcpClient();
                await proxyClient.ConnectAsync(_proxyHost, _proxyPort, cancellationToken).ConfigureAwait(false);
                using var proxyStream = proxyClient.GetStream();

                await proxyStream.WriteAsync(requestBytes, cancellationToken).ConfigureAwait(false);

                using var upstreamResponseCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                upstreamResponseCts.CancelAfter(TimeSpan.FromSeconds(15));

                var proxyResponseBytes = await ReadHttpResponseAsync(proxyStream, upstreamResponseCts.Token).ConfigureAwait(false);
                if (proxyResponseBytes.Length == 0)
                {
                    if (!cancellationToken.IsCancellationRequested)
                    {
                        var fallbackError = "HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\n\r\n";
                        await clientStream.WriteAsync(Encoding.ASCII.GetBytes(fallbackError), cancellationToken).ConfigureAwait(false);
                    }

                    break;
                }

                var proxyResponseText = Encoding.ASCII.GetString(proxyResponseBytes);
                await clientStream.WriteAsync(proxyResponseBytes, cancellationToken).ConfigureAwait(false);

                if (!isConnectRequest)
                {
                    var keepAlive = IsKeepAlive(requestText) && IsKeepAlive(proxyResponseText);
                    if (!keepAlive)
                    {
                        break;
                    }

                    continue;
                }

                var statusCode = ParseHttpStatusCode(proxyResponseText);
                if (statusCode == 407 || statusCode == 0)
                {
                    break;
                }

                if (statusCode != 200)
                {
                    break;
                }

                var tunnel = new HttpProxyTunnelSession(clientStream, proxyStream);
                try
                {
                    await Task.WhenAny(tunnel.ClientToProxyTask, tunnel.ProxyToClientTask).ConfigureAwait(false);
                }
                finally
                {
                    tunnel.Stop();
                }

                break;
            }
        }
        catch (OperationCanceledException)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    var error = "HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\n\r\n";
                    await clientStream.WriteAsync(Encoding.ASCII.GetBytes(error), CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    // ignore response errors once connection is broken.
                }
            }
        }
        catch (Exception)
        {
            try
            {
                var error = "HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\n\r\n";
                await clientStream.WriteAsync(Encoding.ASCII.GetBytes(error), cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // ignore response errors once connection is broken.
            }
        }
        finally
        {
            _activeSessions.TryRemove(sessionId, out var removedClient);
            if (removedClient is not null)
            {
                try
                {
                    removedClient.Dispose();
                }
                catch
                {
                    // ignore cleanup failures while shutting down.
                }
            }
        }
    }

    private static async Task<byte[]> ReadHttpRequestAsync(Stream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[8192];
        var total = 0;

        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            var text = Encoding.ASCII.GetString(buffer, 0, total);
            if (!text.Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                if (total >= buffer.Length)
                {
                    break;
                }

                continue;
            }

            return buffer[..total];
        }

        return buffer[..total];
    }

    private static async Task<byte[]> ReadHttpResponseAsync(Stream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[8192];
        var total = 0;

        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            var text = Encoding.ASCII.GetString(buffer, 0, total);
            var headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (headerEnd < 0)
            {
                if (total >= buffer.Length)
                {
                    break;
                }

                continue;
            }

            var headers = text.Substring(0, headerEnd + 4);
            if (TryGetContentLength(headers, out var contentLength) && contentLength > 0)
            {
                var bodyLength = total - (headerEnd + 4);
                if (bodyLength >= contentLength)
                {
                    return buffer[..total];
                }

                continue;
            }

            return buffer[..total];
        }

        return buffer[..total];
    }

    private static bool TryGetContentLength(string headers, out int contentLength)
    {
        contentLength = 0;

        var lines = headers.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var line in lines)
        {
            if (!line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var value = line.Substring("Content-Length:".Length).Trim();
            return int.TryParse(value, out contentLength);
        }

        return false;
    }

    private static bool IsKeepAlive(string message)
    {
        return message.Contains("Connection: keep-alive", StringComparison.OrdinalIgnoreCase)
            || message.Contains("Proxy-Connection: keep-alive", StringComparison.OrdinalIgnoreCase)
            || message.Contains("HTTP/1.1", StringComparison.OrdinalIgnoreCase)
            && !message.Contains("Connection: close", StringComparison.OrdinalIgnoreCase)
            && !message.Contains("Proxy-Connection: close", StringComparison.OrdinalIgnoreCase);
    }

    private static int ParseHttpStatusCode(string response)
    {
        var firstLine = response.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries)[0];
        var parts = firstLine.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !int.TryParse(parts[1], out var statusCode))
        {
            return 0;
        }

        return statusCode;
    }
}
