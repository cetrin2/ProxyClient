using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ProxyClient.Core;

public sealed class HttpConnectProxyBridge : IAsyncDisposable
{
    private readonly string _proxyHost;
    private readonly int _proxyPort;
    private readonly string _listenHost;
    private readonly int _listenPort;
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Task> _tasks = new();
    private TcpListener? _listener;

    public HttpConnectProxyBridge(string listenHost, int listenPort, string proxyHost, int proxyPort)
    {
        _listenHost = listenHost;
        _listenPort = listenPort;
        _proxyHost = proxyHost;
        _proxyPort = proxyPort;
    }

    public int ListenPort => _listener?.LocalEndpoint is IPEndPoint endpoint ? endpoint.Port : _listenPort;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        var effectiveToken = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _cts.Token).Token;
        _listener = new TcpListener(IPAddress.Parse(_listenHost), _listenPort);
        _listener.Start();

        _tasks.Add(Task.Run(async () =>
        {
            while (!effectiveToken.IsCancellationRequested)
            {
                TcpClient? client = null;

                try
                {
                    client = await _listener.AcceptTcpClientAsync(effectiveToken);
                    _ = Task.Run(() => HandleClientAsync(client, effectiveToken));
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
        }, effectiveToken));
    }

    public async Task StopAsync()
    {
        _cts.Cancel();
        _listener?.Stop();

        if (_tasks.Count > 0)
        {
            await Task.WhenAll(_tasks);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _cts.Dispose();
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using var clientStream = client.GetStream();

        try
        {
            var requestBuffer = new byte[2048];
            var read = await clientStream.ReadAsync(requestBuffer.AsMemory(0, requestBuffer.Length), cancellationToken);
            if (read == 0)
            {
                return;
            }

            var requestText = Encoding.ASCII.GetString(requestBuffer, 0, read);
            if (!requestText.Contains("CONNECT", StringComparison.OrdinalIgnoreCase))
            {
                var error = "HTTP/1.1 405 Method Not Allowed\r\n\r\n";
                await clientStream.WriteAsync(Encoding.ASCII.GetBytes(error), cancellationToken);
                return;
            }

            var proxyClient = new TcpClient();
            await proxyClient.ConnectAsync(_proxyHost, _proxyPort, cancellationToken);
            using var proxyStream = proxyClient.GetStream();

            var connectResponse = "HTTP/1.1 200 Connection established\r\n\r\n";
            await proxyStream.WriteAsync(Encoding.ASCII.GetBytes(connectResponse), cancellationToken);

            var tunnel = new HttpProxyTunnelSession(clientStream, proxyStream);
            try
            {
                await Task.WhenAny(tunnel.ClientToProxyTask, tunnel.ProxyToClientTask);
            }
            finally
            {
                tunnel.Stop();
            }
        }
        catch (Exception)
        {
            var error = "HTTP/1.1 502 Bad Gateway\r\n\r\n";
            try
            {
                await clientStream.WriteAsync(Encoding.ASCII.GetBytes(error), cancellationToken);
            }
            catch
            {
                // ignore client-side response failures
            }
        }
    }
}
