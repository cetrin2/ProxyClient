namespace ProxyClient.Core;

public sealed class ProxyProfileService
{
    private readonly IAppSettingsStore _settingsStore;

    public ProxyProfileService(IAppSettingsStore settingsStore)
    {
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
    }

    public void SaveProfile(ProxyProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var settings = _settingsStore.Load();
        var list = settings.Profiles;

        var existingIndex = list.FindIndex(x => x.Id == profile.Id);
        if (existingIndex >= 0)
        {
            list[existingIndex] = profile;
        }
        else
        {
            list.Add(profile);
        }

        settings.Profiles = list;
        settings.LastSelectedProfileId = profile.Id.ToString();
        _settingsStore.Save(settings);
    }

    public List<ProxyProfile> LoadProfiles()
    {
        var settings = _settingsStore.Load();
        return settings.Profiles;
    }
}
