using System.Text;
using ProxyClient.Core;

namespace ProxyClient.Tests;

public class ProxyTunnelSessionManagerTests
{
    [Fact]
    public async Task Manager_ShouldTrackActiveTunnelSession()
    {
        using var clientStream = new MemoryStream();
        using var proxyStream = new MemoryStream();

        var manager = new ProxyTunnelSessionManager();
        var session = manager.CreateSession(clientStream, proxyStream);

        Assert.NotNull(session);
        Assert.Equal(ProxyTunnelSessionState.Active, manager.State);
        Assert.Same(session, manager.CurrentSession);

        await manager.StopAsync();

        Assert.Equal(ProxyTunnelSessionState.Stopped, manager.State);
    }

    [Fact]
    public async Task Manager_ShouldSupportReplacingSession()
    {
        var manager = new ProxyTunnelSessionManager();

        using var firstClient = new MemoryStream(Encoding.UTF8.GetBytes("first"));
        using var firstProxy = new MemoryStream();
        using var secondClient = new MemoryStream(Encoding.UTF8.GetBytes("second"));
        using var secondProxy = new MemoryStream();

        var firstSession = manager.CreateSession(firstClient, firstProxy);
        var secondSession = manager.CreateSession(secondClient, secondProxy);

        Assert.Same(secondSession, manager.CurrentSession);
        Assert.NotSame(firstSession, secondSession);

        await manager.StopAsync();
        Assert.Equal(ProxyTunnelSessionState.Stopped, manager.State);
    }

    [Fact]
    public async Task Manager_ShouldStopCleanlyWhileTunnelIsActive()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;

        var acceptTask = Task.Run(async () =>
        {
            using var serverClient = await listener.AcceptTcpClientAsync();
            using var serverStream = serverClient.GetStream();
            await serverStream.WriteAsync(new byte[] { 1, 2, 3, 4 });
            await Task.Delay(150);
        });

        using var client = new System.Net.Sockets.TcpClient();
        await client.ConnectAsync(System.Net.IPAddress.Loopback, port);
        using var clientStream = client.GetStream();

        using var proxy = new System.Net.Sockets.TcpClient();
        await proxy.ConnectAsync(System.Net.IPAddress.Loopback, port);
        using var proxyStream = proxy.GetStream();

        var manager = new ProxyTunnelSessionManager();
        var session = manager.CreateSession(clientStream, proxyStream);

        Assert.Equal(ProxyTunnelSessionState.Active, manager.State);
        Assert.Same(session, manager.CurrentSession);

        await manager.StopAsync();

        Assert.Equal(ProxyTunnelSessionState.Stopped, manager.State);
        Assert.Null(manager.CurrentSession);

        await acceptTask;
    }

    [Fact]
    public async Task Manager_ShouldRecoverAfterTemporaryTunnelFailure()
    {
        var manager = new ProxyTunnelSessionManager();

        var faultedClient = new FaultyStream();
        var faultedProxy = new FaultyStream();
        var firstSession = manager.CreateSession(faultedClient, faultedProxy);

        firstSession.Stop();
        await firstSession.StopAsync();

        using var recoveredClient = new MemoryStream();
        using var recoveredProxy = new MemoryStream();
        var recovered = manager.CreateSession(recoveredClient, recoveredProxy);

        Assert.NotNull(recovered);
        Assert.Equal(ProxyTunnelSessionState.Active, manager.State);
        Assert.Same(recovered, manager.CurrentSession);

        await manager.StopAsync();
    }

    [Fact]
    public async Task RuntimeService_ShouldTrackStateTransitionsAndShutdownDependencies()
    {
        var service = new ProxyRuntimeService(() => new FakeProxyConnection());
        var profile = new ProxyProfile
        {
            Name = "Runtime test",
            Protocol = ProxyProtocol.HttpConnect,
            Host = "proxy.example.com",
            Port = 8080
        };

        await service.StartAsync(profile, "127.0.0.1", GetFreeTcpPort());

        Assert.Equal(ProxyRuntimeState.Connected, service.State);
        Assert.NotNull(service.ConnectionManager.CurrentConnection);
        Assert.NotNull(service.BridgeListener);

        var tunnel = service.StartTunnel(new MemoryStream(), new MemoryStream());
        Assert.NotNull(tunnel);
        Assert.Equal(ProxyRuntimeState.TunnelActive, service.State);

        await service.StopAsync();

        Assert.Equal(ProxyRuntimeState.Stopped, service.State);
        Assert.Null(service.ConnectionManager.CurrentConnection);
    }

    [Fact]
    public async Task ConnectionManager_ShouldEmitStructuredTimeoutError()
    {
        var manager = new ProxyConnectionManager(
            () => throw new TimeoutException("The operation timed out."),
            new ProxyConnectionOptions { RetryCount = 0, TimeoutSeconds = 1 });

        ProxyRuntimeErrorInfo? captured = null;
        manager.ErrorOccurred += (_, args) => captured = args.Error;

        var profile = new ProxyProfile
        {
            Name = "Timeout profile",
            Protocol = ProxyProtocol.HttpConnect,
            Host = "proxy.example.com",
            Port = 8080
        };

        await Assert.ThrowsAsync<TimeoutException>(() => manager.ConnectAsync(profile));

        Assert.NotNull(captured);
        Assert.Equal(ProxyErrorCategory.ConnectionTimeout, captured!.Category);
        Assert.Equal("ProxyConnectionManager", captured.Component);
        Assert.Equal("connect", captured.Phase);
        Assert.Contains("timed out", captured.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RuntimeService_ShouldExposeStructuredLogs()
    {
        var service = new ProxyRuntimeService(() => new FakeProxyConnection());
        var profile = new ProxyProfile
        {
            Name = "Runtime error",
            Protocol = ProxyProtocol.HttpConnect,
            Host = "proxy.example.com",
            Port = 8080
        };

        await service.StartAsync(profile, "127.0.0.1", GetFreeTcpPort());

        Assert.NotEmpty(service.StructuredLog);
        Assert.Contains(service.StructuredLog, entry => entry.Component == "ProxyRuntimeService" || entry.Component == "ProxyConnectionManager");
    }

    private static int GetFreeTcpPort()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private sealed class FaultyStream : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            throw new IOException("Temporary tunnel failure.");
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            throw new IOException("Temporary tunnel failure.");
        }
    }

    private sealed class FakeProxyConnection : IProxyConnection
    {
        private ProxyConnectionState _state = ProxyConnectionState.Disconnected;

        public ProxyProtocol Protocol => ProxyProtocol.HttpConnect;

        public ProxyConnectionState State => _state;

        public System.Net.Sockets.TcpClient Socket { get; } = new();

        public System.Net.Sockets.NetworkStream TunnelStream => Socket.GetStream();

        public event EventHandler<ProxyConnectionEventArgs>? StateChanged;

        public event EventHandler<ProxyConnectionErrorEventArgs>? ErrorOccurred;

        public Task ConnectAsync(ProxyProfile profile, CancellationToken cancellationToken = default)
        {
            _state = ProxyConnectionState.Connected;
            StateChanged?.Invoke(this, new ProxyConnectionEventArgs(_state, "connected"));
            return Task.CompletedTask;
        }

        public Task DisconnectAsync(CancellationToken cancellationToken = default)
        {
            _state = ProxyConnectionState.Disconnected;
            StateChanged?.Invoke(this, new ProxyConnectionEventArgs(_state, "disconnected"));
            return Task.CompletedTask;
        }
    }
}
