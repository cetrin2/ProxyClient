using System.Net;
using System.Net.Sockets;
using System.Text;
using ProxyClient.Core;

namespace ProxyClient.Tests;

public class HttpConnectProxyBridgeTests
{
    [Fact]
    public async Task HttpConnectProxyBridge_ShouldForwardTrafficThroughUpstreamProxy()
    {
        var targetListener = new TcpListener(IPAddress.Loopback, 0);
        targetListener.Start();
        var targetPort = ((IPEndPoint)targetListener.LocalEndpoint).Port;

        var remoteTargetTask = Task.Run(async () =>
        {
            using var targetClient = await targetListener.AcceptTcpClientAsync();
            using var stream = targetClient.GetStream();
            var buffer = new byte[1024];
            var count = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length));
            var payload = Encoding.UTF8.GetString(buffer, 0, count);

            Assert.Contains("hello bridge", payload, StringComparison.Ordinal);
            var response = Encoding.UTF8.GetBytes("echo: hello bridge");
            await stream.WriteAsync(response);
        });

        var proxyListener = new TcpListener(IPAddress.Loopback, 0);
        proxyListener.Start();
        var proxyPort = ((IPEndPoint)proxyListener.LocalEndpoint).Port;

        var proxyTask = Task.Run(async () =>
        {
            using var proxyClient = await proxyListener.AcceptTcpClientAsync();
            using var proxyStream = proxyClient.GetStream();

            var buffer = new byte[2048];
            var requestLength = await proxyStream.ReadAsync(buffer.AsMemory(0, buffer.Length));
            var request = Encoding.ASCII.GetString(buffer, 0, requestLength);

            Assert.Contains("CONNECT", request, StringComparison.OrdinalIgnoreCase);
            var response = "HTTP/1.1 200 Connection established\r\n\r\n";
            await proxyStream.WriteAsync(Encoding.ASCII.GetBytes(response));

            using var targetClient = new TcpClient();
            await targetClient.ConnectAsync(IPAddress.Loopback, targetPort);
            using var targetStream = targetClient.GetStream();

            var relayTask1 = ProxyTunnelForwarder.RelayAsync(proxyStream, targetStream, CancellationToken.None);
            var relayTask2 = ProxyTunnelForwarder.RelayAsync(targetStream, proxyStream, CancellationToken.None);
            await Task.WhenAny(relayTask1, relayTask2);
        });

        var bridge = new HttpConnectProxyBridge("127.0.0.1", 0, "127.0.0.1", proxyPort);
        await bridge.StartAsync();

        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, bridge.ListenPort);
            using var clientStream = client.GetStream();
            var connectRequest = $"CONNECT 127.0.0.1:{targetPort} HTTP/1.1\r\nHost: 127.0.0.1:{targetPort}\r\n\r\n";
            await clientStream.WriteAsync(Encoding.ASCII.GetBytes(connectRequest));

            var responseBuffer = new byte[1024];
            var responseLength = await clientStream.ReadAsync(responseBuffer.AsMemory(0, responseBuffer.Length));
            var response = Encoding.ASCII.GetString(responseBuffer, 0, responseLength);
            Assert.Contains("200", response, StringComparison.OrdinalIgnoreCase);

            var payload = Encoding.UTF8.GetBytes("hello bridge");
            await clientStream.WriteAsync(payload);

            var echoBuffer = new byte[1024];
            var echoLength = await clientStream.ReadAsync(echoBuffer.AsMemory(0, echoBuffer.Length));
            var echo = Encoding.UTF8.GetString(echoBuffer, 0, echoLength);
            Assert.Contains("echo: hello bridge", echo, StringComparison.Ordinal);
        }
        finally
        {
            await bridge.StopAsync();
            proxyListener.Stop();
            targetListener.Stop();
        }

        await remoteTargetTask;
        await proxyTask;
    }
}
