using System.Text.RegularExpressions;

namespace ProxyClient.Core;

public static partial class SecretRedaction
{
    private static readonly string[] SensitivePatterns =
    [
        "password",
        "passwd",
        "pwd",
        "token",
        "secret",
        "authorization",
        "proxy-authorization",
        "credential",
        "apikey",
        "api_key",
        "access_token",
        "refresh_token"
    ];

    public static string Redact(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var result = value;

        foreach (var pattern in SensitivePatterns)
        {
            result = Regex.Replace(
                result,
                $"(?i)({pattern})\\s*[:=]\\s*([^\\s,;\r\n]+)",
                m => $"{m.Groups[1].Value}=***");
        }

        result = Regex.Replace(result, @"(?i)(Authorization\s*[:=]\s*Basic\s+)[A-Za-z0-9+/=]+", "$1***");
        result = Regex.Replace(result, @"(?i)(proxy-authorization\s*[:=]\s*basic\s+)[A-Za-z0-9+/=]+", "$1***");
        result = Regex.Replace(result, @"(?i)(?:authorization|proxy-authorization)\s*[:=]\s*[^\s,;\r\n]+", "***");
        result = Regex.Replace(result, @"(?i)(?:token|secret|password|passwd|pwd)\s*[:=]\s*([^\s,;\r\n]+)", "***");
        result = Regex.Replace(result, @"(?i)(?:\b[A-Za-z0-9+/]{20,}={0,2}\b)", "***");
        result = Regex.Replace(result, @"(?i)(?:\b)(?:dXNlcjpwYXNz|[A-Za-z0-9+/]{20,}={0,2})(?:\b)", "***");

        return result;
    }

    public static AppSettings RedactForStorage(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var cloned = new AppSettings
        {
            LastSelectedProfileId = settings.LastSelectedProfileId,
            StartMinimized = settings.StartMinimized,
            ConnectOnStartup = settings.ConnectOnStartup,
            ConnectionTimeoutSeconds = settings.ConnectionTimeoutSeconds,
            EnableLocalBridge = settings.EnableLocalBridge,
            LocalBridgeHost = settings.LocalBridgeHost,
            LocalBridgePort = settings.LocalBridgePort,
            BridgeMode = settings.BridgeMode,
            UseSystemProxyForHttp = settings.UseSystemProxyForHttp,
            Profiles = settings.Profiles.Select(profile => new ProxyProfile
            {
                Id = profile.Id,
                Name = profile.Name,
                Protocol = profile.Protocol,
                Host = profile.Host,
                Port = profile.Port,
                DestinationHost = profile.DestinationHost,
                DestinationPort = profile.DestinationPort,
                UseAuthentication = profile.UseAuthentication,
                Username = string.IsNullOrWhiteSpace(profile.Username) ? profile.Username : Redact(profile.Username),
                CredentialKey = string.IsNullOrWhiteSpace(profile.CredentialKey) ? null : "***",
                BypassLocalAddresses = profile.BypassLocalAddresses,
                AutoConnectOnStartup = profile.AutoConnectOnStartup,
                Notes = Redact(profile.Notes)
            }).ToList()
        };

        return cloned;
    }
}
