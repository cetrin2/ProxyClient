using System.Net;
using System.Net.Sockets;
using ProxyClient.Core;

namespace ProxyClient.Tests;

public class CancellationCleanupTests
{
    [Fact]
    public async Task ProxyTunnelSession_ShouldStopWithoutHangingTasks()
    {
        var client = new MemoryStream();
        var proxy = new MemoryStream();
        var session = new HttpProxyTunnelSession(client, proxy);

        await session.StopAsync();

        Assert.True(session.ClientToProxyTask.IsCompleted || session.ClientToProxyTask.IsCanceled || session.ClientToProxyTask.IsFaulted);
        Assert.True(session.ProxyToClientTask.IsCompleted || session.ProxyToClientTask.IsCanceled || session.ProxyToClientTask.IsFaulted);
    }

    [Fact]
    public async Task ProxyBridgeListener_ShouldShutdownCleanlyAfterDisconnect()
    {
        var port = GetFreeTcpPort();
        var listener = new ProxyBridgeListener("127.0.0.1", port, "127.0.0.1", 80);

        await listener.StartAsync();
        await listener.StopAsync();

        Assert.Empty(listener.ActiveSessions);
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
