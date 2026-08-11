using System.Security.Cryptography;
using System.Text;

namespace ProxyClient.Core;

public interface ISecretStore
{
    void SetSecret(string key, string value);

    string? GetSecret(string key);

    void RemoveSecret(string key);
}

public sealed class ProtectedDataSecretStore : ISecretStore
{
    private readonly Dictionary<string, byte[]> _encryptedSecrets = new(StringComparer.OrdinalIgnoreCase);

    public void SetSecret(string key, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);

        var plaintext = Encoding.UTF8.GetBytes(value);
        var protectedBytes = ProtectedData.Protect(plaintext, null, DataProtectionScope.CurrentUser);
        _encryptedSecrets[key] = protectedBytes;
    }

    public string? GetSecret(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        if (!_encryptedSecrets.TryGetValue(key, out var protectedBytes))
        {
            return null;
        }

        var plaintext = ProtectedData.Unprotect(protectedBytes, null, DataProtectionScope.CurrentUser);
        return Encoding.UTF8.GetString(plaintext);
    }

    public void RemoveSecret(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        _encryptedSecrets.Remove(key);
    }
}
