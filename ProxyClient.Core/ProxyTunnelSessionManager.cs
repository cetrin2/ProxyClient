using System.Collections.Concurrent;

namespace ProxyClient.Core;

public enum ProxyTunnelSessionState
{
    Stopped,
    Active,
    Faulted
}

public sealed class ProxyTunnelSessionManager
{
    private readonly object _sync = new();
    private readonly ConcurrentQueue<string> _log = new();
    private HttpProxyTunnelSession? _currentSession;
    private ProxyTunnelSessionState _state;

    public ProxyTunnelSessionState State
    {
        get
        {
            lock (_sync)
            {
                return _state;
            }
        }
    }

    public HttpProxyTunnelSession? CurrentSession
    {
        get
        {
            lock (_sync)
            {
                return _currentSession;
            }
        }
    }

    public IReadOnlyCollection<string> Log => _log;

    public HttpProxyTunnelSession CreateSession(Stream clientStream, Stream proxyStream)
    {
        ArgumentNullException.ThrowIfNull(clientStream);
        ArgumentNullException.ThrowIfNull(proxyStream);

        lock (_sync)
        {
            if (_currentSession is not null)
            {
                _currentSession.Stop();
                _currentSession.Dispose();
                _currentSession = null;
                LogEvent("Replaced previous active tunnel session.");
            }

            _currentSession = new HttpProxyTunnelSession(clientStream, proxyStream);
            _state = ProxyTunnelSessionState.Active;
            LogEvent("Tunnel session started.");
            return _currentSession;
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        HttpProxyTunnelSession? session;

        lock (_sync)
        {
            session = _currentSession;
        }

        if (session is null)
        {
            lock (_sync)
            {
                _state = ProxyTunnelSessionState.Stopped;
            }

            return;
        }

        try
        {
            await session.StopAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (_sync)
            {
                _currentSession?.Dispose();
                _currentSession = null;
                _state = ProxyTunnelSessionState.Stopped;
                LogEvent("Tunnel session stopped.");
            }
        }
    }

    private void LogEvent(string message)
    {
        _log.Enqueue($"[{DateTime.UtcNow:O}] {message}");
    }
}
