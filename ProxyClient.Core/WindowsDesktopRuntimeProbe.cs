using System.Net;
using System.Net.Sockets;

namespace ProxyClient.Core;

public sealed record WindowsRuntimeValidationResult(
    bool IsWindowsCheckPerformed,
    bool CanBindLocalPort,
    bool RequiresElevationForPort,
    string SecurityNote,
    string FirewallRecommendation,
    string? ManifestNote = null)
{
    public static WindowsRuntimeValidationResult CreateDefault() => new(
        false,
        true,
        false,
        "Windows runtime checks not performed in this environment.",
        "Use a desktop app manifest and confirm the app is allowed to open local listening sockets.",
        null);
}

public sealed class WindowsDesktopRuntimeProbe
{
    public WindowsRuntimeValidationResult ValidateLocalPort(string host, int port)
    {
        var normalizedHost = string.IsNullOrWhiteSpace(host) ? IPAddress.Loopback.ToString() : host;

        try
        {
            var isPrivilegedPort = port is >= 1 and <= 1024;
            using var listener = new TcpListener(IPAddress.Parse(normalizedHost), port);
            listener.Start();

            var canBind = true;
            var requiresElevation = isPrivilegedPort && !Environment.UserName.Contains("admin", StringComparison.OrdinalIgnoreCase);
            var securityNote =
                "Windows desktop runtime can bind a local TCP socket for a bridge/listener; use user-level permissions unless a privileged port is required.";

            var firewallNote =
                "If the app should accept inbound traffic, configure Windows Firewall rules for the chosen local listener port; for outbound-only use, no inbound firewall rule is required.";

            return new WindowsRuntimeValidationResult(
                true,
                canBind,
                requiresElevation,
                securityNote,
                firewallNote,
                "Desktop app manifest should be configured for standard user execution unless elevated access is explicitly needed.");
        }
        catch (SocketException ex)
        {
            var reason = ex.SocketErrorCode == SocketError.AccessDenied
                ? "The process does not have permission to bind this local port."
                : ex.Message;

            return new WindowsRuntimeValidationResult(
                true,
                false,
                port is >= 1 and <= 1024,
                $"Windows binding failed: {reason}",
                "Check Windows Firewall, local port reservation, and whether the app is running with the required privileges.",
                "If a low port is required, either use a non-privileged port or run with the necessary elevated rights.");
        }
        catch (Exception ex)
        {
            return new WindowsRuntimeValidationResult(
                true,
                false,
                false,
                $"Windows runtime check failed: {ex.Message}",
                "Ensure the app is running as a desktop process and the chosen port is available and not blocked by policy.",
                "A standard desktop app with a manifest is sufficient for most local proxy listener scenarios.");
        }
    }
}
