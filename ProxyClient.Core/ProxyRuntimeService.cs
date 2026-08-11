namespace ProxyClient.Core;

public enum ProxyRuntimeState
{
    Stopped,
    Connecting,
    Connected,
    TunnelActive,
    Faulted
}

public sealed class ProxyRuntimeService : IAsyncDisposable
{
    private readonly Func<IProxyConnection> _connectionFactory;
    private readonly ProxyConnectionOptions _connectionOptions;
    private readonly object _sync = new();
    private readonly List<string> _log = new();
    private readonly List<ProxyRuntimeLogEntry> _structuredLog = new();
    private readonly CancellationTokenSource _shutdownCts = new();
    private ProxyConnectionManager? _connectionManager;
    private ProxyTunnelSessionManager? _tunnelSessionManager;
    private ProxyBridgeListener? _bridgeListener;
    private ProxyRuntimeState _state;
    private bool _disposed;

    public ProxyRuntimeService(Func<IProxyConnection>? connectionFactory = null, ProxyConnectionOptions? connectionOptions = null)
    {
        _connectionFactory = connectionFactory ?? (() => new HttpConnectProxyConnection());
        _connectionOptions = connectionOptions ?? new ProxyConnectionOptions();
        _connectionManager = new ProxyConnectionManager(_connectionFactory, _connectionOptions);
        _tunnelSessionManager = new ProxyTunnelSessionManager();
    }

    public ProxyRuntimeState State
    {
        get
        {
            lock (_sync)
            {
                return _state;
            }
        }
    }

    public ProxyConnectionManager ConnectionManager
    {
        get
        {
            lock (_sync)
            {
                return _connectionManager ?? new ProxyConnectionManager(_connectionFactory, _connectionOptions);
            }
        }
    }

    public ProxyTunnelSessionManager TunnelSessionManager
    {
        get
        {
            lock (_sync)
            {
                return _tunnelSessionManager ?? new ProxyTunnelSessionManager();
            }
        }
    }

    public ProxyBridgeListener? BridgeListener
    {
        get
        {
            lock (_sync)
            {
                return _bridgeListener;
            }
        }
    }

    public IReadOnlyCollection<string> Log => _log;

    public IReadOnlyCollection<ProxyRuntimeLogEntry> StructuredLog => _structuredLog;

    public async Task StartAsync(ProxyProfile profile, string bridgeHost = "127.0.0.1", int bridgePort = 3128, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);

        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(ProxyRuntimeService));
        }

        if (!profile.IsValid())
        {
            throw new InvalidOperationException("Proxy profile is invalid.");
        }

        ProxyConnectionManager connectionManager;
        ProxyTunnelSessionManager tunnelManager;
        ProxyBridgeListener bridgeListener;

        lock (_sync)
        {
            if (_connectionManager is not null || _bridgeListener is not null || _tunnelSessionManager is not null)
            {
                LogEvent("Restarting runtime service.");
            }

            _state = ProxyRuntimeState.Connecting;
            connectionManager = new ProxyConnectionManager(_connectionFactory, _connectionOptions);
            tunnelManager = new ProxyTunnelSessionManager();
            bridgeListener = new ProxyBridgeListener(bridgeHost, bridgePort, profile.Host, profile.Port);

            _connectionManager = connectionManager;
            _tunnelSessionManager = tunnelManager;
            _bridgeListener = bridgeListener;

            connectionManager.StateChanged += (_, args) =>
            {
                var message = $"Connection state: {args.State}. {args.Message}";
                LogEvent(message);
                _structuredLog.Add(ProxyRuntimeLogEntry.Create("ProxyRuntimeService", "connect", message));
                UpdateStateFromManagers();
            };

            connectionManager.ErrorOccurred += (_, args) =>
            {
                var error = args.Error;
                var message = $"Connection error: {error.Message}";
                LogEvent(message);
                _structuredLog.Add(ProxyRuntimeLogEntry.Create("ProxyRuntimeService", "connect", message, args.Exception));
                lock (_sync)
                {
                    _state = ProxyRuntimeState.Faulted;
                }
            };
        }

        try
        {
            await connectionManager.ConnectAsync(profile, cancellationToken).ConfigureAwait(false);
            LogEvent("Proxy connection established.");

            await bridgeListener.StartAsync(cancellationToken).ConfigureAwait(false);
            LogEvent($"Bridge started on {bridgeHost}:{bridgeListener.ListenPort}.");

            lock (_sync)
            {
                if (_connectionManager == connectionManager)
                {
                    _state = _connectionManager.State == ProxyConnectionState.Connected
                        ? ProxyRuntimeState.Connected
                        : ProxyRuntimeState.Stopped;
                }
            }
        }
        catch
        {
            lock (_sync)
            {
                _state = ProxyRuntimeState.Faulted;
            }

            throw;
        }
    }

    public HttpProxyTunnelSession StartTunnel(Stream clientStream, Stream proxyStream)
    {
        ArgumentNullException.ThrowIfNull(clientStream);
        ArgumentNullException.ThrowIfNull(proxyStream);

        ProxyTunnelSessionManager tunnelManager;
        lock (_sync)
        {
            tunnelManager = _tunnelSessionManager ?? throw new InvalidOperationException("Runtime service is not initialized.");
        }

        var tunnel = tunnelManager.CreateSession(clientStream, proxyStream);

        lock (_sync)
        {
            _state = ProxyRuntimeState.TunnelActive;
        }

        LogEvent("Tunnel started.");
        _structuredLog.Add(ProxyRuntimeLogEntry.Create("ProxyRuntimeService", "tunnel", "Tunnel started."));
        return tunnel;
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return;
        }

        ProxyConnectionManager? connectionManager;
        ProxyTunnelSessionManager? tunnelManager;
        ProxyBridgeListener? bridgeListener;

        lock (_sync)
        {
            _shutdownCts.Cancel();
            connectionManager = _connectionManager;
            tunnelManager = _tunnelSessionManager;
            bridgeListener = _bridgeListener;
        }

        if (bridgeListener is not null)
        {
            try
            {
                await bridgeListener.StopAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                LogEvent($"Bridge stop error: {ex.Message}");
            }
        }

        if (tunnelManager is not null)
        {
            try
            {
                await tunnelManager.StopAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                LogEvent($"Tunnel stop error: {ex.Message}");
            }
        }

        if (connectionManager is not null)
        {
            try
            {
                await connectionManager.DisconnectAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                LogEvent("Shutdown canceled while disconnecting connection.");
            }
            catch (Exception ex)
            {
                LogEvent($"Shutdown error while disconnecting connection: {ex.Message}");
            }
        }

        lock (_sync)
        {
            _connectionManager = null;
            _tunnelSessionManager = null;
            _bridgeListener = null;
            _state = ProxyRuntimeState.Stopped;
            LogEvent("Runtime service stopped.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await StopAsync().ConfigureAwait(false);
        _shutdownCts.Dispose();
    }

    private void UpdateStateFromManagers()
    {
        lock (_sync)
        {
            if (_tunnelSessionManager is not null && _tunnelSessionManager.State == ProxyTunnelSessionState.Active)
            {
                _state = ProxyRuntimeState.TunnelActive;
                return;
            }

            _state = _connectionManager is not null && _connectionManager.State == ProxyConnectionState.Connected
                ? ProxyRuntimeState.Connected
                : ProxyRuntimeState.Stopped;
        }
    }

    private void LogEvent(string message)
    {
        lock (_sync)
        {
            _log.Add($"[{DateTime.UtcNow:O}] {SecretRedaction.Redact(message)}");
        }
    }
}

