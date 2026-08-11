using System.Collections.Concurrent;

namespace ProxyClient.Core;

public sealed class ProxyConnectionOptions
{
    public int RetryCount { get; set; } = 2;
    public int RetryDelayMilliseconds { get; set; } = 200;
    public int BackoffMultiplier { get; set; } = 2;
    public int MaxRetryDelayMilliseconds { get; set; } = 5000;
    public bool CleanupSocketOnFailure { get; set; } = true;
    public int TimeoutSeconds { get; set; } = 15;

    public int GetRetryDelayMilliseconds(int attemptNumber)
    {
        if (attemptNumber <= 1)
        {
            return RetryDelayMilliseconds;
        }

        var delay = RetryDelayMilliseconds;
        for (var index = 1; index < attemptNumber; index++)
        {
            delay = Math.Min(delay * BackoffMultiplier, MaxRetryDelayMilliseconds);
        }

        return delay;
    }
}

public sealed class ProxyConnectionManager
{
    private readonly Func<IProxyConnection> _connectionFactory;
    private readonly ProxyConnectionOptions _options;
    private readonly ConcurrentQueue<string> _log = new();
    private readonly ConcurrentQueue<ProxyRuntimeLogEntry> _structuredLog = new();
    private IProxyConnection? _currentConnection;

    public event EventHandler<ProxyConnectionEventArgs>? StateChanged;

    public event EventHandler<ProxyConnectionErrorEventArgs>? ErrorOccurred;

    public ProxyConnectionManager(Func<IProxyConnection> connectionFactory, ProxyConnectionOptions? options = null)
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
        _options = options ?? new ProxyConnectionOptions();
    }

    public ProxyConnectionState State => _currentConnection?.State ?? ProxyConnectionState.Disconnected;

    public IProxyConnection? CurrentConnection => _currentConnection;

    public IReadOnlyCollection<string> Log => _log;

    public IReadOnlyCollection<ProxyRuntimeLogEntry> StructuredLog => _structuredLog;

    public async Task ConnectAsync(ProxyProfile profile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);

        if (_currentConnection is not null && _currentConnection.State == ProxyConnectionState.Connected)
        {
            LogEvent("Connection is already active.");
            return;
        }

        var lastException = default(Exception);

        for (var attempt = 1; attempt <= _options.RetryCount + 1; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            LogEvent($"Connecting attempt {attempt}/{_options.RetryCount + 1} to {profile.Host}:{profile.Port}.");

            try
            {
                _currentConnection = _connectionFactory();
                _currentConnection.StateChanged += (_, args) =>
                {
                    var message = $"State => {args.State}: {args.Message}";
                    LogEvent(message);
                    _structuredLog.Enqueue(ProxyRuntimeLogEntry.Create("ProxyConnectionManager", "connect", message));
                    StateChanged?.Invoke(this, args);
                };
                _currentConnection.ErrorOccurred += (_, args) =>
                {
                    var error = args.Error;
                    var message = $"Error: {error.Message}";
                    LogEvent(message);
                    _structuredLog.Enqueue(ProxyRuntimeLogEntry.Create("ProxyConnectionManager", "connect", message, error.Exception));
                    ErrorOccurred?.Invoke(this, args);
                };

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(_options.TimeoutSeconds));

                await _currentConnection.ConnectAsync(profile, timeoutCts.Token);
                LogEvent("Connection established successfully.");
                StateChanged?.Invoke(this, new ProxyConnectionEventArgs(_currentConnection.State, "Connection established successfully."));
                return;
            }
            catch (Exception ex)
            {
                lastException = ex;
                var normalized = new ProxyConnectionErrorEventArgs(ex, ex.Message);
                LogEvent($"Connect attempt failed: {normalized.Error.Message}");
                _structuredLog.Enqueue(ProxyRuntimeLogEntry.Create(
                    "ProxyConnectionManager",
                    "connect",
                    $"Connect attempt failed: {normalized.Error.Message}",
                    ex));

                if (_options.CleanupSocketOnFailure)
                {
                    try
                    {
                        if (_currentConnection is not null)
                        {
                            await _currentConnection.DisconnectAsync(cancellationToken).ConfigureAwait(false);
                        }
                    }
                    catch (Exception cleanupException)
                    {
                        LogEvent($"Socket cleanup after failed attempt failed: {cleanupException.Message}");
                        _structuredLog.Enqueue(ProxyRuntimeLogEntry.Create(
                            "ProxyConnectionManager",
                            "cleanup",
                            $"Socket cleanup after failed attempt failed: {cleanupException.Message}",
                            cleanupException));
                    }
                    finally
                    {
                        _currentConnection = null;
                    }
                }

                ErrorOccurred?.Invoke(this, normalized);

                if (attempt <= _options.RetryCount)
                {
                    var retryDelay = _options.GetRetryDelayMilliseconds(attempt);
                    LogEvent($"Retrying connection in {retryDelay} ms (attempt {attempt + 1}/{_options.RetryCount + 1}).");
                    _structuredLog.Enqueue(ProxyRuntimeLogEntry.Create(
                        "ProxyConnectionManager",
                        "retry",
                        $"Retrying connection in {retryDelay} ms (attempt {attempt + 1}/{_options.RetryCount + 1})."));
                    await Task.Delay(retryDelay, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        if (_currentConnection is not null)
        {
            _currentConnection = null;
        }

        throw lastException ?? new InvalidOperationException("Unable to establish proxy connection.");
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        if (_currentConnection is null)
        {
            LogEvent("No active connection to disconnect.");
            StateChanged?.Invoke(this, new ProxyConnectionEventArgs(ProxyConnectionState.Disconnected, "No active connection to disconnect."));
            return;
        }

        LogEvent("Disconnecting active proxy connection.");
        try
        {
            await _currentConnection.DisconnectAsync(cancellationToken);
        }
        finally
        {
            _currentConnection = null;
            LogEvent("Connection disconnected.");
            StateChanged?.Invoke(this, new ProxyConnectionEventArgs(ProxyConnectionState.Disconnected, "Connection disconnected."));
        }
    }

    private void LogEvent(string message)
    {
        _log.Enqueue($"[{DateTime.UtcNow:O}] {SecretRedaction.Redact(message)}");
    }
}

