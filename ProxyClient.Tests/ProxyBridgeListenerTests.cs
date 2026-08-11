using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using ProxyClient.Core;

namespace ProxyClient.Tests;

public class ProxyBridgeListenerTests
{
    [Fact]
    public async Task Listener_ShouldHandleHttpProxyRequestAndReturnUpstreamResponse()
    {
        var upstreamPort = GetFreeTcpPort();
        var listenPort = GetFreeTcpPort();

        using var upstreamListener = new TcpListener(IPAddress.Loopback, upstreamPort);
        upstreamListener.Start();

        var upstreamTask = Task.Run(async () =>
        {
            using var proxyClient = await upstreamListener.AcceptTcpClientAsync();
            using var proxyStream = proxyClient.GetStream();

            var requestBytes = await ReadHttpMessageAsync(proxyStream);
            var request = Encoding.ASCII.GetString(requestBytes);
            Assert.Contains("GET http://example.test/ HTTP/1.1", request, StringComparison.OrdinalIgnoreCase);

            var response = "HTTP/1.1 200 OK\r\nContent-Length: 12\r\nConnection: close\r\n\r\nHello world!";
            await proxyStream.WriteAsync(Encoding.ASCII.GetBytes(response));
        });

        var listener = new ProxyBridgeListener("127.0.0.1", listenPort, "127.0.0.1", upstreamPort);
        await listener.StartAsync();

        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, listenPort);
            using var clientStream = client.GetStream();

            var request = "GET http://example.test/ HTTP/1.1\r\nHost: example.test\r\nProxy-Connection: Keep-Alive\r\n\r\n";
            await clientStream.WriteAsync(Encoding.ASCII.GetBytes(request));

            var responseBytes = await ReadHttpMessageAsync(clientStream);
            var response = Encoding.ASCII.GetString(responseBytes);
            Assert.Contains("200 OK", response, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Hello world!", response, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            await listener.StopAsync();
        }

        await upstreamTask;
    }

    [Fact]
    public async Task Listener_ShouldForwardUpstreamAuthenticationChallenge()
    {
        var upstreamPort = GetFreeTcpPort();
        var listenPort = GetFreeTcpPort();

        using var upstreamListener = new TcpListener(IPAddress.Loopback, upstreamPort);
        upstreamListener.Start();

        var upstreamTask = Task.Run(async () =>
        {
            using var proxyClient = await upstreamListener.AcceptTcpClientAsync();
            using var proxyStream = proxyClient.GetStream();

            var requestBytes = await ReadHttpMessageAsync(proxyStream);
            var request = Encoding.ASCII.GetString(requestBytes);
            Assert.Contains("CONNECT example.test:443", request, StringComparison.OrdinalIgnoreCase);

            var response = "HTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=\"proxy\"\r\nContent-Length: 0\r\n\r\n";
            await proxyStream.WriteAsync(Encoding.ASCII.GetBytes(response));
        });

        var listener = new ProxyBridgeListener("127.0.0.1", listenPort, "127.0.0.1", upstreamPort);
        await listener.StartAsync();

        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, listenPort);
            using var clientStream = client.GetStream();

            var request = "CONNECT example.test:443 HTTP/1.1\r\nHost: example.test:443\r\n\r\n";
            await clientStream.WriteAsync(Encoding.ASCII.GetBytes(request));

            var responseBytes = await ReadHttpMessageAsync(clientStream);
            var response = Encoding.ASCII.GetString(responseBytes);
            Assert.Contains("407 Proxy Authentication Required", response, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            await listener.StopAsync();
        }

        await upstreamTask;
    }

    [Fact]
    public async Task Listener_ShouldSupportMultipleConcurrentClientsWithFragmentedPayloads()
    {
        var upstreamPort = GetFreeTcpPort();
        var listenPort = GetFreeTcpPort();

        using var upstreamListener = new TcpListener(IPAddress.Loopback, upstreamPort);
        upstreamListener.Start();

        var proxyTask = Task.Run(async () =>
        {
            for (var i = 0; i < 2; i++)
            {
                using var proxyClient = await upstreamListener.AcceptTcpClientAsync();
                using var proxyStream = proxyClient.GetStream();

                var connectRequest = await ReadHttpMessageAsync(proxyStream);
                var requestText = Encoding.ASCII.GetString(connectRequest);
                Assert.Contains("CONNECT", requestText, StringComparison.OrdinalIgnoreCase);

                await proxyStream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection established\r\n\r\n"));

                var payload = new byte[32];
                var total = 0;
                while (total < 12)
                {
                    var read = await proxyStream.ReadAsync(payload.AsMemory(total, payload.Length - total));
                    if (read == 0)
                    {
                        break;
                    }

                    total += read;
                }

                Assert.Equal("hello world!", Encoding.UTF8.GetString(payload, 0, total).TrimEnd('\0'));

                var reply = Encoding.UTF8.GetBytes("pong");
                await proxyStream.WriteAsync(reply);
            }
        });

        var listener = new ProxyBridgeListener("127.0.0.1", listenPort, "127.0.0.1", upstreamPort);
        await listener.StartAsync();

        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        try
        {
            Assert.Empty(listener.ActiveSessions);

            var tasks = Enumerable.Range(0, 2).Select(async index =>
            {
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, listenPort);
                using var clientStream = client.GetStream();

                var connectRequest = $"CONNECT example{index}.test:443 HTTP/1.1\r\nHost: example{index}.test:443\r\n\r\n";
                await clientStream.WriteAsync(Encoding.ASCII.GetBytes(connectRequest));

                var response = Encoding.ASCII.GetString(await ReadHttpMessageAsync(clientStream));
                Assert.Contains("200 Connection established", response, StringComparison.OrdinalIgnoreCase);

                await clientStream.WriteAsync(Encoding.UTF8.GetBytes("hel"));
                await Task.Delay(50);
                await clientStream.WriteAsync(Encoding.UTF8.GetBytes("lo world!"));

                var reply = Encoding.UTF8.GetString(await ReadWithTimeoutAsync(clientStream, timeoutCts.Token));
                Assert.Equal("pong", reply.TrimEnd('\0'));
            });

            await Task.WhenAll(tasks);
            Assert.Empty(listener.ActiveSessions);
        }
        finally
        {
            await listener.StopAsync();
        }

        await proxyTask;
    }

    [Fact]
    public async Task Listener_ShouldForwardTcpTrafficEndToEndThroughProxyAndTarget()
    {
        var targetPort = GetFreeTcpPort();
        var proxyPort = GetFreeTcpPort();
        var listenPort = GetFreeTcpPort();

        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        using var targetListener = new TcpListener(IPAddress.Loopback, targetPort);
        targetListener.Start();

        var targetTask = Task.Run(async () =>
        {
            using var targetClient = await targetListener.AcceptTcpClientAsync(timeoutCts.Token);
            using var targetStream = targetClient.GetStream();

            var incoming = await ReadWithTimeoutAsync(targetStream, timeoutCts.Token);
            Assert.Equal("hello from client", Encoding.UTF8.GetString(incoming).TrimEnd('\0'));

            var response = Encoding.UTF8.GetBytes("hello from target");
            await targetStream.WriteAsync(response, timeoutCts.Token);
        });

        using var proxyListener = new TcpListener(IPAddress.Loopback, proxyPort);
        proxyListener.Start();

        var proxyTask = Task.Run(async () =>
        {
            using var proxyClient = await proxyListener.AcceptTcpClientAsync(timeoutCts.Token);
            using var proxyStream = proxyClient.GetStream();

            var connectBuffer = await ReadWithTimeoutAsync(proxyStream, timeoutCts.Token);
            var connectRequest = Encoding.ASCII.GetString(connectBuffer);
            Assert.Contains($"CONNECT 127.0.0.1:{targetPort}", connectRequest, StringComparison.OrdinalIgnoreCase);

            await proxyStream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection established\r\n\r\n"), timeoutCts.Token);

            using var targetClient = new TcpClient();
            await targetClient.ConnectAsync(IPAddress.Loopback, targetPort, timeoutCts.Token);
            using var targetStream = targetClient.GetStream();

            var clientPayload = await ReadWithTimeoutAsync(proxyStream, timeoutCts.Token);
            await targetStream.WriteAsync(clientPayload, timeoutCts.Token);

            var targetReply = await ReadWithTimeoutAsync(targetStream, timeoutCts.Token);
            await proxyStream.WriteAsync(targetReply, timeoutCts.Token);
        });

        var listener = new ProxyBridgeListener("127.0.0.1", listenPort, "127.0.0.1", proxyPort);
        await listener.StartAsync(timeoutCts.Token);

        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, listenPort, timeoutCts.Token);
            using var clientStream = client.GetStream();

            var connectRequest = $"CONNECT 127.0.0.1:{targetPort} HTTP/1.1\r\nHost: 127.0.0.1:{targetPort}\r\n\r\n";
            await clientStream.WriteAsync(Encoding.ASCII.GetBytes(connectRequest), timeoutCts.Token);

            var responseText = Encoding.ASCII.GetString(await ReadWithTimeoutAsync(clientStream, timeoutCts.Token));
            Assert.Contains("200 Connection established", responseText, StringComparison.OrdinalIgnoreCase);

            await clientStream.WriteAsync(Encoding.UTF8.GetBytes("hello from client"), timeoutCts.Token);

            var replyText = Encoding.UTF8.GetString(await ReadWithTimeoutAsync(clientStream, timeoutCts.Token));
            Assert.Equal("hello from target", replyText.TrimEnd('\0'));
        }
        finally
        {
            await listener.StopAsync();
        }

        await Task.WhenAll(proxyTask, targetTask);
    }

    [Fact]
    public async Task Listener_ShouldRetryWhenAuthenticationFailsOnce()
    {
        var retryCount = 0;
        var manager = new ProxyConnectionManager(() =>
        {
            retryCount++;
            return retryCount == 1
                ? new FailingAuthenticationConnection()
                : new SuccessfulConnectConnection();
        }, new ProxyConnectionOptions { RetryCount = 1, RetryDelayMilliseconds = 10, TimeoutSeconds = 5 });

        var profile = new ProxyProfile
        {
            Name = "Retry auth test",
            Protocol = ProxyProtocol.HttpConnect,
            Host = "proxy.example.com",
            Port = 8080,
            Username = "user",
            UseAuthentication = true,
            CredentialKey = "retry-auth"
        };

        await manager.ConnectAsync(profile);

        Assert.Equal(2, retryCount);
        Assert.Equal(ProxyConnectionState.Connected, manager.State);
    }

    [Fact]
    public async Task Listener_ShouldHandleRealClientTrafficThroughBridge()
    {
        var upstreamPort = GetFreeTcpPort();
        var listenPort = GetFreeTcpPort();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        using var upstreamListener = new TcpListener(IPAddress.Loopback, upstreamPort);
        upstreamListener.Start();

        var upstreamTask = Task.Run(async () =>
        {
            using var upstreamClient = await upstreamListener.AcceptTcpClientAsync(cts.Token);
            using var upstreamStream = upstreamClient.GetStream();

            var connectRequest = await ReadHttpMessageAsync(upstreamStream, cts.Token);
            var requestText = Encoding.ASCII.GetString(connectRequest);
            Assert.Contains("CONNECT", requestText, StringComparison.OrdinalIgnoreCase);

            await upstreamStream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection established\r\n\r\n"), cts.Token);

            var payload = await ReadWithTimeoutAsync(upstreamStream, cts.Token);
            await upstreamStream.WriteAsync(payload, cts.Token);
        });

        var listener = new ProxyBridgeListener("127.0.0.1", listenPort, "127.0.0.1", upstreamPort);
        await listener.StartAsync(cts.Token);

        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, listenPort, cts.Token);
            using var clientStream = client.GetStream();

            var connectRequest = "CONNECT target.local:443 HTTP/1.1\r\nHost: target.local:443\r\n\r\n";
            await clientStream.WriteAsync(Encoding.ASCII.GetBytes(connectRequest), cts.Token);

            var connectResponse = await ReadHttpMessageAsync(clientStream, cts.Token);
            var connectText = Encoding.ASCII.GetString(connectResponse);
            Assert.Contains("200 Connection established", connectText, StringComparison.OrdinalIgnoreCase);

            var payload = Encoding.UTF8.GetBytes("hello real client traffic");
            await clientStream.WriteAsync(payload, cts.Token);

            var echo = await ReadWithTimeoutAsync(clientStream, cts.Token);
            Assert.Equal(payload, echo);
        }
        finally
        {
            await listener.StopAsync();
        }

        await upstreamTask;
    }

    [Fact]
    public async Task Listener_ShouldTransferLargePayloadThroughTunnel()
    {
        var upstreamPort = GetFreeTcpPort();
        var listenPort = GetFreeTcpPort();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        using var upstreamListener = new TcpListener(IPAddress.Loopback, upstreamPort);
        upstreamListener.Start();

        var upstreamTask = Task.Run(async () =>
        {
            using var upstreamClient = await upstreamListener.AcceptTcpClientAsync(cts.Token);
            using var upstreamStream = upstreamClient.GetStream();

            var connectRequest = await ReadHttpMessageAsync(upstreamStream, cts.Token);
            Assert.Contains("CONNECT", Encoding.ASCII.GetString(connectRequest), StringComparison.OrdinalIgnoreCase);
            await upstreamStream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection established\r\n\r\n"), cts.Token);

            var payload = new byte[512 * 1024];
            var received = new MemoryStream();
            while (received.Length < payload.Length)
            {
                var chunk = new byte[4096];
                var read = await upstreamStream.ReadAsync(chunk.AsMemory(0, chunk.Length), cts.Token);
                if (read == 0)
                {
                    break;
                }

                received.Write(chunk, 0, read);
            }

            await upstreamStream.WriteAsync(received.ToArray(), cts.Token);
        });

        var listener = new ProxyBridgeListener("127.0.0.1", listenPort, "127.0.0.1", upstreamPort);
        await listener.StartAsync(cts.Token);

        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, listenPort, cts.Token);
            using var clientStream = client.GetStream();

            var connectRequest = "CONNECT target.local:443 HTTP/1.1\r\nHost: target.local:443\r\n\r\n";
            await clientStream.WriteAsync(Encoding.ASCII.GetBytes(connectRequest), cts.Token);

            var connectResponse = await ReadHttpMessageAsync(clientStream, cts.Token);
            Assert.Contains("200 Connection established", Encoding.ASCII.GetString(connectResponse), StringComparison.OrdinalIgnoreCase);

            var payload = Enumerable.Range(0, 512 * 1024).Select(i => (byte)(i % 251)).ToArray();
            await clientStream.WriteAsync(payload, cts.Token);

            var echo = await ReadExactAsync(clientStream, payload.Length, cts.Token);
            Assert.Equal(payload.Length, echo.Length);
            Assert.Equal(payload, echo);
        }
        finally
        {
            await listener.StopAsync();
        }

        await upstreamTask;
    }

    [Fact]
    public async Task Listener_ShouldSupportMultipleConcurrentClients()
    {
        var upstreamPort = GetFreeTcpPort();
        var listenPort = GetFreeTcpPort();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        using var upstreamListener = new TcpListener(IPAddress.Loopback, upstreamPort);
        upstreamListener.Start();

        var upstreamTask = Task.Run(async () =>
        {
            for (var i = 0; i < 3; i++)
            {
                using var upstreamClient = await upstreamListener.AcceptTcpClientAsync(cts.Token);
                using var upstreamStream = upstreamClient.GetStream();

                var connectRequest = await ReadHttpMessageAsync(upstreamStream, cts.Token);
                Assert.Contains("CONNECT", Encoding.ASCII.GetString(connectRequest), StringComparison.OrdinalIgnoreCase);
                await upstreamStream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection established\r\n\r\n"), cts.Token);

                var payload = await ReadWithTimeoutAsync(upstreamStream, cts.Token);
                await upstreamStream.WriteAsync(payload, cts.Token);
            }
        });

        var listener = new ProxyBridgeListener("127.0.0.1", listenPort, "127.0.0.1", upstreamPort);
        await listener.StartAsync(cts.Token);

        try
        {
            var tasks = Enumerable.Range(0, 3).Select(async index =>
            {
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, listenPort, cts.Token);
                using var clientStream = client.GetStream();

                var connectRequest = $"CONNECT target{index}.local:443 HTTP/1.1\r\nHost: target{index}.local:443\r\n\r\n";
                await clientStream.WriteAsync(Encoding.ASCII.GetBytes(connectRequest), cts.Token);

                var connectResponse = await ReadHttpMessageAsync(clientStream, cts.Token);
                Assert.Contains("200 Connection established", Encoding.ASCII.GetString(connectResponse), StringComparison.OrdinalIgnoreCase);

                var payload = Encoding.UTF8.GetBytes($"payload-{index}");
                await clientStream.WriteAsync(payload, cts.Token);

                var echo = await ReadWithTimeoutAsync(clientStream, cts.Token);
                Assert.Equal(payload, echo);
            });

            await Task.WhenAll(tasks);
        }
        finally
        {
            await listener.StopAsync();
        }

        await upstreamTask;
    }

    [Fact]
    public async Task Listener_ShouldReachRealHttpEndpointThroughBridge()
    {
        var upstreamPort = GetFreeTcpPort();
        var listenPort = GetFreeTcpPort();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));

        using var upstreamListener = new TcpListener(IPAddress.Loopback, upstreamPort);
        upstreamListener.Start();

        var upstreamTask = Task.Run(async () =>
        {
            using var upstreamClient = await upstreamListener.AcceptTcpClientAsync(cts.Token);
            using var upstreamStream = upstreamClient.GetStream();

            var requestBytes = await ReadHttpMessageAsync(upstreamStream, cts.Token);
            var requestText = Encoding.ASCII.GetString(requestBytes);
            Assert.Contains("GET http://example.com/ HTTP/1.1", requestText, StringComparison.OrdinalIgnoreCase);

            using var targetClient = new TcpClient();
            await targetClient.ConnectAsync("example.com", 80, cts.Token);
            using var targetStream = targetClient.GetStream();

            var targetRequest = "GET / HTTP/1.1\r\nHost: example.com\r\nConnection: close\r\nUser-Agent: ProxyClient-RealTargetTest\r\n\r\n";
            await targetStream.WriteAsync(Encoding.ASCII.GetBytes(targetRequest), cts.Token);

            var targetResponseBytes = await ReadUntilClosedAsync(targetStream, cts.Token);
            await upstreamStream.WriteAsync(targetResponseBytes, cts.Token);
        });

        var listener = new ProxyBridgeListener("127.0.0.1", listenPort, "127.0.0.1", upstreamPort);
        await listener.StartAsync(cts.Token);

        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, listenPort, cts.Token);
            using var clientStream = client.GetStream();

            var request = "GET http://example.com/ HTTP/1.1\r\nHost: example.com\r\nProxy-Connection: Keep-Alive\r\n\r\n";
            await clientStream.WriteAsync(Encoding.ASCII.GetBytes(request), cts.Token);

            var responseBytes = await ReadHttpMessageAsync(clientStream, cts.Token);
            var responseText = Encoding.ASCII.GetString(responseBytes);
            Assert.Contains("200", responseText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("HTTP/1.1 200", responseText, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            await listener.StopAsync();
        }

        await upstreamTask;
    }

    [Fact]
    public async Task Listener_ShouldTunnelRealHttpsEndpointThroughConnectBridge()
    {
        var upstreamPort = GetFreeTcpPort();
        var listenPort = GetFreeTcpPort();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        using var upstreamListener = new TcpListener(IPAddress.Loopback, upstreamPort);
        upstreamListener.Start();

        var upstreamTask = Task.Run(async () =>
        {
            using var upstreamClient = await upstreamListener.AcceptTcpClientAsync(cts.Token);
            using var upstreamStream = upstreamClient.GetStream();

            var connectRequestBytes = await ReadHttpMessageAsync(upstreamStream, cts.Token);
            var connectRequest = Encoding.ASCII.GetString(connectRequestBytes);
            Assert.Contains("CONNECT example.com:443", connectRequest, StringComparison.OrdinalIgnoreCase);

            using var targetClient = new TcpClient();
            await targetClient.ConnectAsync("example.com", 443, cts.Token);
            using var targetStream = targetClient.GetStream();

            await upstreamStream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection established\r\n\r\n"), cts.Token);

            var tunnel = new HttpProxyTunnelSession(upstreamStream, targetStream);
            try
            {
                await Task.WhenAny(tunnel.ClientToProxyTask, tunnel.ProxyToClientTask).ConfigureAwait(false);
            }
            finally
            {
                tunnel.Stop();
            }
        });

        var listener = new ProxyBridgeListener("127.0.0.1", listenPort, "127.0.0.1", upstreamPort);
        await listener.StartAsync(cts.Token);

        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, listenPort, cts.Token);
            using var clientStream = client.GetStream();

            var connectRequest = "CONNECT example.com:443 HTTP/1.1\r\nHost: example.com:443\r\n\r\n";
            await clientStream.WriteAsync(Encoding.ASCII.GetBytes(connectRequest), cts.Token);

            var connectResponse = await ReadHttpMessageAsync(clientStream, cts.Token);
            Assert.Contains("200 Connection established", Encoding.ASCII.GetString(connectResponse), StringComparison.OrdinalIgnoreCase);

            using var ssl = new SslStream(clientStream, leaveInnerStreamOpen: false, (_, _, _, _) => true);
            await ssl.AuthenticateAsClientAsync("example.com", null, System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13, false);

            var httpsRequest = "GET / HTTP/1.1\r\nHost: example.com\r\nConnection: close\r\nUser-Agent: ProxyClient-RealTargetTest\r\n\r\n";
            await ssl.WriteAsync(Encoding.ASCII.GetBytes(httpsRequest), cts.Token);
            await ssl.FlushAsync(cts.Token);

            var httpsResponse = await ReadUntilClosedAsync(ssl, cts.Token);
            var httpsText = Encoding.ASCII.GetString(httpsResponse);
            Assert.Contains("200", httpsText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("HTTP/1.1 200", httpsText, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            await listener.StopAsync();
        }

        await upstreamTask;
    }

    [Fact]
    public async Task Listener_ShouldFailGracefullyWhenUpstreamDoesNotRespond()
    {
        var upstreamPort = GetFreeTcpPort();
        var listenPort = GetFreeTcpPort();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        using var upstreamListener = new TcpListener(IPAddress.Loopback, upstreamPort);
        upstreamListener.Start();

        var upstreamTask = Task.Run(async () =>
        {
            using var upstreamClient = await upstreamListener.AcceptTcpClientAsync(cts.Token);
            using var upstreamStream = upstreamClient.GetStream();
            _ = await ReadHttpMessageAsync(upstreamStream, cts.Token);
            await Task.Delay(TimeSpan.FromSeconds(2), cts.Token);
        });

        var listener = new ProxyBridgeListener("127.0.0.1", listenPort, "127.0.0.1", upstreamPort);
        await listener.StartAsync(cts.Token);

        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, listenPort, cts.Token);
            using var clientStream = client.GetStream();

            var request = "GET http://example.test/ HTTP/1.1\r\nHost: example.test\r\n\r\n";
            await clientStream.WriteAsync(Encoding.ASCII.GetBytes(request), cts.Token);

            var responseBytes = await ReadWithTimeoutAsync(clientStream, cts.Token);
            var responseText = Encoding.ASCII.GetString(responseBytes);
            Assert.Contains("502", responseText, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            await listener.StopAsync();
        }

        await upstreamTask;
    }

    private static async Task<byte[]> ReadWithTimeoutAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

        var buffer = new byte[1024];
        var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), timeoutCts.Token);
        return buffer[..read];
    }

    private static async Task<byte[]> ReadHttpMessageAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));

        var buffer = new byte[4096];
        var total = 0;

        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), timeoutCts.Token);
            if (read == 0)
            {
                break;
            }

            total += read;
            var text = Encoding.ASCII.GetString(buffer, 0, total);
            if (text.Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                var headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                var headers = text.Substring(0, headerEnd);

                if (headers.Contains("Content-Length:", StringComparison.OrdinalIgnoreCase))
                {
                    var matches = System.Text.RegularExpressions.Regex.Match(headers, "Content-Length:\\s*(\\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (matches.Success && int.TryParse(matches.Groups[1].Value, out var contentLength))
                    {
                        var bodyLength = total - (headerEnd + 4);
                        if (bodyLength >= contentLength)
                        {
                            break;
                        }
                    }
                }
                else if (!headers.Contains("Transfer-Encoding:", StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }
            }
        }

        return buffer[..total];
    }

    private static Task<byte[]> ReadHttpMessageAsync(Stream stream) => ReadHttpMessageAsync(stream, CancellationToken.None);

    private sealed class FailingAuthenticationConnection : IProxyConnection
    {
        public ProxyProtocol Protocol => ProxyProtocol.HttpConnect;

        public ProxyConnectionState State => ProxyConnectionState.Disconnected;

        public TcpClient Socket { get; } = new();

        public NetworkStream TunnelStream => Socket.GetStream();

        public event EventHandler<ProxyConnectionEventArgs>? StateChanged;

        public event EventHandler<ProxyConnectionErrorEventArgs>? ErrorOccurred;

        public Task ConnectAsync(ProxyProfile profile, CancellationToken cancellationToken = default)
        {
            throw new InvalidOperationException("Proxy authentication required.");
        }

        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class SuccessfulConnectConnection : IProxyConnection
    {
        public ProxyProtocol Protocol => ProxyProtocol.HttpConnect;

        public ProxyConnectionState State => ProxyConnectionState.Connected;

        public TcpClient Socket { get; } = new();

        public NetworkStream TunnelStream => Socket.GetStream();

        public event EventHandler<ProxyConnectionEventArgs>? StateChanged;

        public event EventHandler<ProxyConnectionErrorEventArgs>? ErrorOccurred;

        public Task ConnectAsync(ProxyProfile profile, CancellationToken cancellationToken = default)
        {
            StateChanged?.Invoke(this, new ProxyConnectionEventArgs(ProxyConnectionState.Connected, "Connected."));
            return Task.CompletedTask;
        }

        public Task DisconnectAsync(CancellationToken cancellationToken = default)
        {
            StateChanged?.Invoke(this, new ProxyConnectionEventArgs(ProxyConnectionState.Disconnected, "Disconnected."));
            return Task.CompletedTask;
        }
    }

    private static async Task<byte[]> ReadUntilClosedAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));

        var buffer = new byte[65536];
        using var ms = new MemoryStream();

        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), timeoutCts.Token);
            if (read == 0)
            {
                break;
            }

            ms.Write(buffer, 0, read);
        }

        return ms.ToArray();
    }

    private static async Task<byte[]> ReadExactAsync(Stream stream, int length, CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));

        var buffer = new byte[4096];
        using var ms = new MemoryStream();

        while (ms.Length < length)
        {
            var toRead = Math.Min(buffer.Length, length - (int)ms.Length);
            var read = await stream.ReadAsync(buffer.AsMemory(0, toRead), timeoutCts.Token);
            if (read == 0)
            {
                break;
            }

            ms.Write(buffer, 0, read);
        }

        return ms.ToArray();
    }

    private static int GetFreeTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
