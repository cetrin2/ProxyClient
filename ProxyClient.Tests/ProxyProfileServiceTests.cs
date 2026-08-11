using System.Net;
using System.Net.Sockets;
using System.Text;
using ProxyClient.Core;

namespace ProxyClient.Tests;

public class ProxyProfileServiceTests
{
    private sealed class TrackingProxyConnection : IProxyConnection
    {
        private readonly bool _failOnce;
        private ProxyConnectionState _state;
        private bool _connected;

        public TrackingProxyConnection(bool failOnce = false)
        {
            _failOnce = failOnce;
        }

        public ProxyProtocol Protocol => ProxyProtocol.HttpConnect;

        public ProxyConnectionState State => _state;

        public TcpClient Socket { get; } = new();

        public NetworkStream TunnelStream => Socket.GetStream();

        public int DisconnectCalls { get; private set; }

        public event EventHandler<ProxyConnectionEventArgs>? StateChanged;
        public event EventHandler<ProxyConnectionErrorEventArgs>? ErrorOccurred;

        public Task ConnectAsync(ProxyProfile profile, CancellationToken cancellationToken = default)
        {
            if (_failOnce && !_connected)
            {
                _connected = true;
                _state = ProxyConnectionState.Failed;
                StateChanged?.Invoke(this, new ProxyConnectionEventArgs(_state));
                throw new TimeoutException("simulated transient loss");
            }

            _state = ProxyConnectionState.Connected;
            _connected = true;
            StateChanged?.Invoke(this, new ProxyConnectionEventArgs(_state));
            return Task.CompletedTask;
        }

        public Task DisconnectAsync(CancellationToken cancellationToken = default)
        {
            DisconnectCalls++;
            _state = ProxyConnectionState.Disconnected;
            StateChanged?.Invoke(this, new ProxyConnectionEventArgs(_state));
            return Task.CompletedTask;
        }
    }

    private sealed class CountingProxyConnection : IProxyConnection
    {
        private readonly int _failuresBeforeSuccess;
        private readonly int _timeoutMilliseconds;
        private int _attempts;
        private ProxyConnectionState _state;

        public CountingProxyConnection(int failuresBeforeSuccess, int timeoutMilliseconds)
        {
            _failuresBeforeSuccess = failuresBeforeSuccess;
            _timeoutMilliseconds = timeoutMilliseconds;
        }

        public ProxyProtocol Protocol => ProxyProtocol.HttpConnect;

        public ProxyConnectionState State => _state;

        public TcpClient Socket => new();

        public NetworkStream TunnelStream => throw new NotSupportedException();

        public int Attempts => _attempts;

        public event EventHandler<ProxyConnectionEventArgs>? StateChanged;
        public event EventHandler<ProxyConnectionErrorEventArgs>? ErrorOccurred;

        public Task ConnectAsync(ProxyProfile profile, CancellationToken cancellationToken = default)
        {
            _attempts++;
            _state = ProxyConnectionState.Connecting;
            StateChanged?.Invoke(this, new ProxyConnectionEventArgs(_state));

            if (_attempts <= _failuresBeforeSuccess)
            {
                _state = ProxyConnectionState.Failed;
                StateChanged?.Invoke(this, new ProxyConnectionEventArgs(_state));
                throw new TimeoutException("simulated timeout");
            }

            _state = ProxyConnectionState.Connected;
            StateChanged?.Invoke(this, new ProxyConnectionEventArgs(_state));
            return Task.CompletedTask;
        }

        public Task DisconnectAsync(CancellationToken cancellationToken = default)
        {
            _state = ProxyConnectionState.Disconnected;
            StateChanged?.Invoke(this, new ProxyConnectionEventArgs(_state));
            return Task.CompletedTask;
        }
    }

    [Fact]
    public void SaveAndLoad_ShouldPersistProfiles()
    {
        var path = Path.Combine(Path.GetTempPath(), $"proxyclient-tests-{Guid.NewGuid():N}.json");
        var store = new JsonAppSettingsStore(path);
        var service = new ProxyProfileService(store);

        var profile = new ProxyProfile
        {
            Name = "Office Proxy",
            Protocol = ProxyProtocol.HttpConnect,
            Host = "proxy.local",
            Port = 8080,
            UseAuthentication = true,
            Username = "admin"
        };

        service.SaveProfile(profile);
        var profiles = service.LoadProfiles();

        Assert.Single(profiles);
        Assert.Equal("Office Proxy", profiles[0].Name);
        Assert.Equal("proxy.local", profiles[0].Host);

        File.Delete(path);
    }

    [Fact]
    public async Task ConnectAsync_ShouldCreateHttpConnectTunnel()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            var buffer = new byte[2048];
            var count = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length));
            var request = Encoding.ASCII.GetString(buffer, 0, count);

            Assert.Contains("CONNECT", request, StringComparison.OrdinalIgnoreCase);
            var response = "HTTP/1.1 200 Connection established\r\n\r\n";
            var bytes = Encoding.ASCII.GetBytes(response);
            await stream.WriteAsync(bytes);
        });

        var profile = new ProxyProfile
        {
            Name = "Loopback proxy",
            Protocol = ProxyProtocol.HttpConnect,
            Host = "127.0.0.1",
            Port = port
        };

        var connection = new HttpConnectProxyConnection();
        await connection.ConnectAsync(profile);

        Assert.Equal(ProxyConnectionState.Connected, connection.State);

        await connection.DisconnectAsync();
        await serverTask;
    }

    [Fact]
    public async Task ConnectAsync_ShouldIncludeBasicAuthorizationHeader()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            var buffer = new byte[2048];
            var count = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length));
            var request = Encoding.ASCII.GetString(buffer, 0, count);

            Assert.Contains("Proxy-Authorization: Basic", request, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("dXNlcjpwYXNz", request, StringComparison.OrdinalIgnoreCase);

            var response = "HTTP/1.1 200 Connection established\r\n\r\n";
            var bytes = Encoding.ASCII.GetBytes(response);
            await stream.WriteAsync(bytes);
        });

        var secretStore = new ProtectedDataSecretStore();
        const string credentialKey = "proxy:auth";
        secretStore.SetSecret(credentialKey, "pass");

        var profile = new ProxyProfile
        {
            Name = "Secure proxy",
            Protocol = ProxyProtocol.HttpConnect,
            Host = "127.0.0.1",
            Port = port,
            Username = "user",
            CredentialKey = credentialKey,
            UseAuthentication = true
        };

        var connection = new HttpConnectProxyConnection(secretStore);
        await connection.ConnectAsync(profile);

        Assert.Equal(ProxyConnectionState.Connected, connection.State);
        await connection.DisconnectAsync();
        await serverTask;
    }

    [Fact]
    public async Task ConnectAsync_ShouldThrowWhenProxyRequiresAuthentication()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            var buffer = new byte[2048];
            var count = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length));
            _ = Encoding.ASCII.GetString(buffer, 0, count);

            var response = "HTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=\"proxy\"\r\n\r\n";
            var bytes = Encoding.ASCII.GetBytes(response);
            await stream.WriteAsync(bytes);
        });

        var profile = new ProxyProfile
        {
            Name = "Need auth proxy",
            Protocol = ProxyProtocol.HttpConnect,
            Host = "127.0.0.1",
            Port = port,
            Username = "user",
            CredentialKey = "proxy:missing",
            UseAuthentication = true
        };

        var connection = new HttpConnectProxyConnection();

        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.ConnectAsync(profile));
        Assert.Equal(ProxyConnectionState.Failed, connection.State);

        await serverTask;
    }

    [Fact]
    public async Task ConnectionManager_ShouldRetryFailedConnection()
    {
        var attempts = 0;
        var factory = new Func<IProxyConnection>(() =>
        {
            attempts++;
            return new CountingProxyConnection(attempts == 1 ? 1 : 0, 10);
        });

        var manager = new ProxyConnectionManager(factory, new ProxyConnectionOptions
        {
            RetryCount = 2,
            RetryDelayMilliseconds = 10,
            TimeoutSeconds = 1
        });

        var profile = new ProxyProfile
        {
            Name = "Retry profile",
            Protocol = ProxyProtocol.HttpConnect,
            Host = "proxy.example.com",
            Port = 8080
        };

        await manager.ConnectAsync(profile);

        Assert.Equal(ProxyConnectionState.Connected, manager.State);
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task ConnectionManager_ShouldUseExponentialBackoffAndCleanupFailedSocket()
    {
        var firstConnection = new TrackingProxyConnection(failOnce: true);
        var secondConnection = new TrackingProxyConnection();
        var current = 0;
        var factory = new Func<IProxyConnection>(() =>
        {
            current++;
            return current == 1 ? firstConnection : secondConnection;
        });

        var options = new ProxyConnectionOptions
        {
            RetryCount = 2,
            RetryDelayMilliseconds = 100,
            BackoffMultiplier = 2,
            MaxRetryDelayMilliseconds = 250,
            TimeoutSeconds = 1,
            CleanupSocketOnFailure = true
        };

        var manager = new ProxyConnectionManager(factory, options);
        var profile = new ProxyProfile
        {
            Name = "Backoff profile",
            Protocol = ProxyProtocol.HttpConnect,
            Host = "proxy.example.com",
            Port = 8080
        };

        await manager.ConnectAsync(profile);

        Assert.Equal(2, current);
        Assert.Equal(1, firstConnection.DisconnectCalls);
        Assert.Equal(ProxyConnectionState.Connected, manager.State);
        Assert.Equal(200, options.GetRetryDelayMilliseconds(2));
    }

    [Fact]
    public async Task ProxyTunnelForwarder_ShouldRelayPayloadBetweenStreams()
    {
        var request = Encoding.UTF8.GetBytes("hello through tunnel");
        await using var localStream = new MemoryStream();
        await localStream.WriteAsync(request);
        localStream.Position = 0;

        await using var remoteStream = new MemoryStream();

        var relayTask = ProxyTunnelForwarder.RelayAsync(localStream, remoteStream, CancellationToken.None);
        await relayTask;

        var payload = remoteStream.ToArray();
        Assert.Equal(request, payload);
    }
}
