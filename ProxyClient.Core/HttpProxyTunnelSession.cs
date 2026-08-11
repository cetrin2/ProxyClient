namespace ProxyClient.Core;

public sealed class HttpProxyTunnelSession : IDisposable
{
    private readonly Stream _clientStream;
    private readonly Stream _proxyStream;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _clientToProxyTask;
    private readonly Task _proxyToClientTask;

    public HttpProxyTunnelSession(Stream clientStream, Stream proxyStream)
    {
        _clientStream = clientStream ?? throw new ArgumentNullException(nameof(clientStream));
        _proxyStream = proxyStream ?? throw new ArgumentNullException(nameof(proxyStream));

        _clientToProxyTask = Task.Run(() => ProxyTunnelForwarder.RelayAsync(_clientStream, _proxyStream, _cts.Token));
        _proxyToClientTask = Task.Run(() => ProxyTunnelForwarder.RelayAsync(_proxyStream, _clientStream, _cts.Token));
    }

    public Task ClientToProxyTask => _clientToProxyTask;

    public Task ProxyToClientTask => _proxyToClientTask;

    public void Stop()
    {
        _cts.Cancel();
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        Stop();

        try
        {
            await Task.WhenAll(_clientToProxyTask, _proxyToClientTask).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // expected during intentional shutdown.
        }
        catch (ObjectDisposedException)
        {
            // expected when the underlying streams are closed during teardown.
        }
    }

    public void Dispose()
    {
        Stop();
        _clientStream.Dispose();
        _proxyStream.Dispose();
        _cts.Dispose();
    }
}
