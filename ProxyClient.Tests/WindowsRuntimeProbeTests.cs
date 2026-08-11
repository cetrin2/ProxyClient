using ProxyClient.Core;

namespace ProxyClient.Tests;

public class WindowsRuntimeProbeTests
{
    [Fact]
    public void Probe_ShouldIdentifyLocalPortBindingCapability()
    {
        var probe = new WindowsDesktopRuntimeProbe();
        var port = GetFreeTcpPort();

        var result = probe.ValidateLocalPort("127.0.0.1", port);

        Assert.True(result.IsWindowsCheckPerformed);
        Assert.True(result.CanBindLocalPort);
        Assert.False(result.RequiresElevationForPort);
        Assert.NotNull(result.SecurityNote);
    }

    [Fact]
    public void Probe_ShouldFlagPrivilegedPortsWhenNotElevated()
    {
        var probe = new WindowsDesktopRuntimeProbe();

        var result = probe.ValidateLocalPort("127.0.0.1", 80);

        Assert.True(result.IsWindowsCheckPerformed);
        Assert.True(result.RequiresElevationForPort || result.CanBindLocalPort);
        Assert.Contains("firewall", result.FirewallRecommendation, StringComparison.OrdinalIgnoreCase);
    }

    private static int GetFreeTcpPort()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
