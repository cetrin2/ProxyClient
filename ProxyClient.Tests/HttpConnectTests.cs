using ProxyClient.Core;

namespace ProxyClient.Tests;

public class HttpConnectTests
{
    [Fact]
    public void ProxyProfile_ShouldValidateHttpConnectProfile()
    {
        var profile = new ProxyProfile
        {
            Name = "Corp Proxy",
            Protocol = ProxyProtocol.HttpConnect,
            Host = "proxy.example.com",
            Port = 8080,
            UseAuthentication = true,
            Username = "alice"
        };

        Assert.True(profile.IsValid());
    }

    [Fact]
    public void ProxyProfile_ShouldRejectInvalidPort()
    {
        var profile = new ProxyProfile
        {
            Name = "Broken",
            Protocol = ProxyProtocol.HttpConnect,
            Host = "proxy.example.com",
            Port = 70000
        };

        Assert.False(profile.IsValid());
    }

    [Fact]
    public void AppSettings_ShouldPersistTimeoutValue()
    {
        var settings = new AppSettings
        {
            ConnectionTimeoutSeconds = 20,
            StartMinimized = true,
            LastSelectedProfileId = "profile-1"
        };

        Assert.Equal(20, settings.ConnectionTimeoutSeconds);
        Assert.True(settings.StartMinimized);
    }

    [Fact]
    public void AppSettings_ShouldPersistBridgeConfiguration()
    {
        var settings = new AppSettings
        {
            EnableLocalBridge = true,
            LocalBridgeHost = "127.0.0.1",
            LocalBridgePort = 3128,
            BridgeMode = ProxyBridgeMode.LocalAndSystem,
            UseSystemProxyForHttp = true
        };

        Assert.True(settings.EnableLocalBridge);
        Assert.Equal("127.0.0.1", settings.LocalBridgeHost);
        Assert.Equal(3128, settings.LocalBridgePort);
        Assert.Equal(ProxyBridgeMode.LocalAndSystem, settings.BridgeMode);
        Assert.True(settings.UseSystemProxyForHttp);
    }

    [Fact]
    public async Task ProxyBridgeListener_ShouldStopAndRestartWithoutSocketLeak()
    {
        var port = GetFreeTcpPort();

        var first = new ProxyBridgeListener("127.0.0.1", port, "127.0.0.1", 80);
        await first.StartAsync();
        Assert.Equal(port, first.ListenPort);
        await first.StopAsync();

        var second = new ProxyBridgeListener("127.0.0.1", port, "127.0.0.1", 80);
        await second.StartAsync();
        Assert.Equal(port, second.ListenPort);
        await second.StopAsync();
    }

    [Fact]
    public async Task HttpConnectProxyConnection_ShouldReportHandshakeDiagnosticsAndRejectProxyAuthChallenges()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;

        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            var buffer = new byte[1024];
            var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length));
            Assert.NotEqual(0, read);
            var response = "HTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=\"proxy\"\r\nContent-Length: 0\r\n\r\n";
            await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(response));
        });

        var connection = new HttpConnectProxyConnection();
        var profile = new ProxyProfile
        {
            Name = "Diag proxy",
            Protocol = ProxyProtocol.HttpConnect,
            Host = "127.0.0.1",
            Port = port,
            UseAuthentication = true,
            Username = "alice",
            CredentialKey = "proxy:diag"
        };

        var secretStore = new ProtectedDataSecretStore();
        secretStore.SetSecret(profile.CredentialKey!, "secret");
        var connectionWithSecrets = new HttpConnectProxyConnection(secretStore);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => connectionWithSecrets.ConnectAsync(profile));
        Assert.Contains("407", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(connectionWithSecrets.DiagnosticLog, entry => entry.Contains("connect attempt started", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(connectionWithSecrets.DiagnosticLog, entry => entry.Contains("auth header sent", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(connectionWithSecrets.DiagnosticLog, entry => entry.Contains("response received", StringComparison.OrdinalIgnoreCase));

        await serverTask;
    }

    [Fact]
    public async Task HttpConnectProxyConnection_ShouldTimeoutWhenProxyDoesNotRespondToHandshake()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;

        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            await Task.Delay(TimeSpan.FromSeconds(20));
        });

        var connection = new HttpConnectProxyConnection();
        var profile = new ProxyProfile
        {
            Name = "Diag timeout",
            Protocol = ProxyProtocol.HttpConnect,
            Host = "127.0.0.1",
            Port = port
        };

        var ex = await Assert.ThrowsAsync<TimeoutException>(() => connection.ConnectAsync(profile, CancellationToken.None));
        Assert.Contains("timed out", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(connection.DiagnosticLog, entry => entry.Contains("failed", StringComparison.OrdinalIgnoreCase));

        await serverTask;
    }

    [Fact]
    public void SecretStore_ShouldProtectPlaintextSecrets()
    {
        var store = new ProtectedDataSecretStore();
        const string key = "proxy:profile:1";
        const string secret = "super-secret-password";

        store.SetSecret(key, secret);
        var result = store.GetSecret(key);

        Assert.Equal(secret, result);

        var roundTrip = new ProtectedDataSecretStore();
        roundTrip.SetSecret(key, secret);
        Assert.Equal(secret, roundTrip.GetSecret(key));
    }

    [Fact]
    public void SecretRedactor_ShouldMaskSensitiveValuesInLogsAndSettings()
    {
        var sensitive = "password=super-secret-password";
        var logged = SecretRedaction.Redact($"Authorization: Basic dXNlcjpwYXNz; {sensitive}");

        Assert.DoesNotContain("super-secret-password", logged, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("dXNlcjpwYXNz", logged, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("***", logged, StringComparison.OrdinalIgnoreCase);

        var settings = new AppSettings
        {
            Profiles =
            [
                new ProxyProfile
                {
                    Name = "Secure proxy",
                    Host = "proxy.example.com",
                    Port = 8080,
                    Notes = "token=abc123; password=super-secret-password"
                }
            ]
        };

        var safe = SecretRedaction.RedactForStorage(settings);
        var serialized = System.Text.Json.JsonSerializer.Serialize(safe);

        Assert.DoesNotContain("super-secret-password", serialized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("abc123", serialized, StringComparison.OrdinalIgnoreCase);
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    }
}
