using System.Net.Sockets;
using System.Text;

namespace ProxyClient.Core;

public enum ProxyConnectionState
{
    Disconnected,
    Connecting,
    Connected,
    Disconnecting,
    Failed
}

public interface IProxyConnection
{
    ProxyProtocol Protocol { get; }

    ProxyConnectionState State { get; }

    TcpClient Socket { get; }

    NetworkStream TunnelStream { get; }

    Task ConnectAsync(ProxyProfile profile, CancellationToken cancellationToken = default);

    Task DisconnectAsync(CancellationToken cancellationToken = default);

    event EventHandler<ProxyConnectionEventArgs>? StateChanged;

    event EventHandler<ProxyConnectionErrorEventArgs>? ErrorOccurred;
}

public sealed record ProxyConnectionEventArgs(ProxyConnectionState State, string? Message = null);

public sealed record ProxyConnectionErrorEventArgs(Exception Exception, string? Message = null)
{
    public ProxyRuntimeErrorInfo Error => ProxyRuntimeErrorInfo.Create(
        Exception is TimeoutException ? ProxyErrorCategory.ConnectionTimeout :
        Exception is InvalidOperationException operationException && operationException.Message.Contains("authentication", StringComparison.OrdinalIgnoreCase)
            ? ProxyErrorCategory.AuthenticationRequired :
        Exception is SocketException or IOException ? ProxyErrorCategory.EndpointUnreachable :
        ProxyErrorCategory.ConnectionFailed,
        "ProxyConnectionManager",
        "connect",
        Exception,
        Message ?? Exception.Message);
}

public sealed class HttpConnectProxyConnection : IProxyConnection
{
    private readonly ISecretStore? _secretStore;
    private readonly TcpClient _tcpClient = new();
    private readonly List<string> _diagnosticLog = new();
    private ProxyConnectionState _state = ProxyConnectionState.Disconnected;

    public HttpConnectProxyConnection(ISecretStore? secretStore = null)
    {
        _secretStore = secretStore;
    }

    public IReadOnlyCollection<string> DiagnosticLog => _diagnosticLog;

    public ProxyProtocol Protocol => ProxyProtocol.HttpConnect;

    public ProxyConnectionState State => _state;

    public TcpClient Socket => _tcpClient;

    public NetworkStream TunnelStream => _tcpClient.GetStream();

    public event EventHandler<ProxyConnectionEventArgs>? StateChanged;

    public event EventHandler<ProxyConnectionErrorEventArgs>? ErrorOccurred;

    public async Task ConnectAsync(ProxyProfile profile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);

        try
        {
            if (!profile.IsValid())
            {
                throw new InvalidOperationException("The proxy profile is not valid.");
            }

            if (profile.Protocol != ProxyProtocol.HttpConnect)
            {
                throw new InvalidOperationException("This connection implementation only supports HTTP CONNECT.");
            }

            _state = ProxyConnectionState.Connecting;
            LogDiagnostic("connect attempt started");
            OnStateChanged(_state, "Starting HTTP CONNECT connection.");

            cancellationToken.ThrowIfCancellationRequested();

            var connectTimeout = TimeSpan.FromSeconds(15);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(connectTimeout);

            LogDiagnostic($"connecting to {profile.Host}:{profile.Port}");
            await _tcpClient.ConnectAsync(profile.Host, profile.Port, timeoutCts.Token);

            var targetHost = profile.GetConnectTargetHost();
            var targetPort = profile.GetConnectTargetPort();
            var requestBuilder = new StringBuilder();
            requestBuilder.Append($"CONNECT {targetHost}:{targetPort} HTTP/1.1\r\n");
            requestBuilder.Append($"Host: {targetHost}:{targetPort}\r\n");
            requestBuilder.Append("Proxy-Connection: Keep-Alive\r\n");

            if (profile.UseAuthentication)
            {
                var username = profile.Username ?? string.Empty;
                var password = string.Empty;

                if (!string.IsNullOrWhiteSpace(profile.CredentialKey) && _secretStore is not null)
                {
                    password = _secretStore.GetSecret(profile.CredentialKey) ?? string.Empty;
                }

                var raw = $"{username}:{password}";
                var authHeader = Convert.ToBase64String(Encoding.UTF8.GetBytes(raw));
                requestBuilder.Append($"Proxy-Authorization: Basic {authHeader}\r\n");
                LogDiagnostic("auth header sent");
            }

            requestBuilder.Append("\r\n");

            var requestBytes = Encoding.ASCII.GetBytes(requestBuilder.ToString());
            await TunnelStream.WriteAsync(requestBytes, timeoutCts.Token);
            LogDiagnostic("CONNECT request sent");

            var response = await ReadHttpResponseAsync(TunnelStream, timeoutCts.Token);
            LogDiagnostic("response received");

            var statusCode = ParseStatusCode(response);
            if (statusCode == 407)
            {
                var message = "Proxy authentication required.";
                LogDiagnostic($"proxy auth challenge: {statusCode}");
                throw new InvalidOperationException(message + " " + response.Trim());
            }

            if (statusCode == 502)
            {
                var message = "Proxy returned 502 bad gateway.";
                LogDiagnostic($"proxy returned 502: {response.Trim()}");
                throw new InvalidOperationException(message + " " + response.Trim());
            }

            if (statusCode != 200)
            {
                var message = $"Proxy CONNECT failed with HTTP {statusCode}.";
                LogDiagnostic($"proxy failed: {statusCode}");
                throw new InvalidOperationException(message + " " + response.Trim());
            }

            _state = ProxyConnectionState.Connected;
            LogDiagnostic("HTTP CONNECT succeeded");
            OnStateChanged(_state, "HTTP CONNECT connection established.");
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            _state = ProxyConnectionState.Failed;
            LogDiagnostic("handshake timed out");
            LogDiagnostic("failed: TimeoutException: Proxy CONNECT handshake timed out.");
            throw new TimeoutException("Proxy CONNECT handshake timed out.", ex);
        }
        catch (Exception ex)
        {
            _state = ProxyConnectionState.Failed;
            LogDiagnostic($"failed: {ex.GetType().Name}: {ex.Message}");
            ErrorOccurred?.Invoke(this, new ProxyConnectionErrorEventArgs(ex, ex.Message));
            throw;
        }
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (_state == ProxyConnectionState.Disconnected)
        {
            return;
        }

        _state = ProxyConnectionState.Disconnecting;
        OnStateChanged(_state, "Disconnecting HTTP CONNECT connection.");

        await Task.Yield();

        _tcpClient.Dispose();

        _state = ProxyConnectionState.Disconnected;
        OnStateChanged(_state, "HTTP CONNECT connection closed.");
    }

    private static int ParseStatusCode(string response)
    {
        var lines = response.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0)
        {
            return 0;
        }

        var parts = lines[0].Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !int.TryParse(parts[1], out var statusCode))
        {
            return 0;
        }

        return statusCode;
    }

    private static async Task<string> ReadHttpResponseAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[1024];
        var responseBuilder = new StringBuilder();

        while (true)
        {
            var readBytes = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken);
            if (readBytes == 0)
            {
                break;
            }

            responseBuilder.Append(Encoding.ASCII.GetString(buffer, 0, readBytes));

            if (responseBuilder.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                break;
            }

            if (responseBuilder.Length > 8192)
            {
                throw new InvalidOperationException("HTTP proxy response is too large.");
            }
        }

        return responseBuilder.ToString();
    }

    private void OnStateChanged(ProxyConnectionState state, string? message)
    {
        StateChanged?.Invoke(this, new ProxyConnectionEventArgs(state, message));
    }

    private void LogDiagnostic(string message)
    {
        _diagnosticLog.Add($"[{DateTime.UtcNow:O}] {message}");
    }
}
