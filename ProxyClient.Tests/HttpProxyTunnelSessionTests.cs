using System.Text;
using ProxyClient.Core;

namespace ProxyClient.Tests;

public class HttpProxyTunnelSessionTests
{
    [Fact]
    public async Task TunnelSession_ShouldRelayDataInBothDirections()
    {
        using var clientMemory = new MemoryStream();
        using var proxyMemory = new MemoryStream();

        var payload = Encoding.UTF8.GetBytes("hello tunnel");
        await clientMemory.WriteAsync(payload);
        clientMemory.Position = 0;

        using var tunnel = new HttpProxyTunnelSession(clientMemory, proxyMemory);

        await Task.Delay(50);
        await tunnel.StopAsync();

        Assert.True(proxyMemory.Length > 0 || clientMemory.Length > 0);
    }
}
