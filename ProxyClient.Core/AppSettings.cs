using System.Text.Json;

namespace ProxyClient.Core;

public enum ProxyBridgeMode
{
    Disabled = 0,
    LocalListener = 1,
    LocalAndSystem = 2,
    SystemOnly = 3
}

public sealed class AppSettings
{
    public string LastSelectedProfileId { get; set; } = string.Empty;

    public bool StartMinimized { get; set; }

    public bool ConnectOnStartup { get; set; }

    public int ConnectionTimeoutSeconds { get; set; } = 15;

    public bool EnableLocalBridge { get; set; } = true;

    public string LocalBridgeHost { get; set; } = "127.0.0.1";

    public int LocalBridgePort { get; set; } = 3128;

    public ProxyBridgeMode BridgeMode { get; set; } = ProxyBridgeMode.LocalListener;

    public bool UseSystemProxyForHttp { get; set; }

    public List<ProxyProfile> Profiles { get; set; } = new();
}

public interface IAppSettingsStore
{
    AppSettings Load();

    void Save(AppSettings settings);
}

public sealed class JsonAppSettingsStore : IAppSettingsStore
{
    private readonly string _path;

    public JsonAppSettingsStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = path;
    }

    public AppSettings Load()
    {
        if (!File.Exists(_path))
        {
            return new AppSettings();
        }

        try
        {
            var json = File.ReadAllText(_path);
            return JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
        }
        catch (IOException)
        {
            return new AppSettings();
        }
        catch (UnauthorizedAccessException)
        {
            return new AppSettings();
        }
        catch (JsonException)
        {
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var sanitized = SecretRedaction.RedactForStorage(settings);
        var json = JsonSerializer.Serialize(sanitized, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(_path, json);
    }
}
