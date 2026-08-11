namespace ProxyClient.Core;

public sealed class SettingsService
{
    private readonly IAppSettingsStore _settingsStore;

    public SettingsService(IAppSettingsStore settingsStore)
    {
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
    }

    public AppSettings Load()
    {
        return _settingsStore.Load();
    }

    public void Save(AppSettings settings)
    {
        _settingsStore.Save(settings);
    }
}
