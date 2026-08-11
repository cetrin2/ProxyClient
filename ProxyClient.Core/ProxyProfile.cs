namespace ProxyClient.Core;

public enum ProxyProtocol
{
    HttpConnect = 1,
    Socks5 = 2
}

public sealed class ProxyProfile
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public string Name { get; set; } = string.Empty;

    public ProxyProtocol Protocol { get; set; } = ProxyProtocol.HttpConnect;

    public string Host { get; set; } = string.Empty;

    public int Port { get; set; }

    public string? DestinationHost { get; set; }

    public int DestinationPort { get; set; }

    public bool UseAuthentication { get; set; }

    public string? Username { get; set; }

    public string? CredentialKey { get; set; }

    public bool BypassLocalAddresses { get; set; }

    public bool AutoConnectOnStartup { get; set; }

    public string? Notes { get; set; }

    public string GetConnectTargetHost() => string.IsNullOrWhiteSpace(DestinationHost) ? Host : DestinationHost;

    public int GetConnectTargetPort() => DestinationPort > 0 ? DestinationPort : Port;

    public bool IsValid()
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            return false;
        }

        var targetHost = GetConnectTargetHost();
        var targetPort = GetConnectTargetPort();

        if (string.IsNullOrWhiteSpace(targetHost))
        {
            return false;
        }

        if (targetPort is < 1 or > 65535)
        {
            return false;
        }

        return Protocol switch
        {
            ProxyProtocol.HttpConnect => true,
            ProxyProtocol.Socks5 => true,
            _ => false
        };
    }
}
