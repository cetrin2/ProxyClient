using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using ProxyClient.Core;

namespace ProxyClient.App;

public class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

public sealed class RelayCommand : ICommand
{
    private readonly Func<object?, Task>? _asyncExecute;
    private readonly Action<object?>? _execute;
    private readonly Func<object?, bool>? _canExecute;

    public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public RelayCommand(Func<object?, Task> execute, Func<object?, bool>? canExecute = null)
    {
        _asyncExecute = execute;
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;

    public void Execute(object? parameter)
    {
        if (_asyncExecute is not null)
        {
            _ = Task.Run(() => _asyncExecute(parameter));
            return;
        }

        _execute?.Invoke(parameter);
    }

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

public sealed class MainWindowViewModel : ObservableObject
{
    private readonly ProtectedDataSecretStore _secretStore = new();
    private readonly ProxyProfileService _profileService;
    private readonly JsonAppSettingsStore _settingsStore;
    private ProxyConnectionManager? _connectionManager;

    private string _connectionName = "HTTP Proxy";
    private string _serverHost = "proxy.example.com";
    private string _port = "8080";
    private string _username = string.Empty;
    private string _password = string.Empty;
    private string _statusText = "Готово";
    private bool _statusIsError;
    private bool _isBusy;
    private ProxyConnectionState _connectionState = ProxyConnectionState.Disconnected;
    private ProxyProfile? _selectedProfile;
    private string _connectionLog = string.Empty;
    private AppSettings _appSettings;
    private bool _enableLocalBridge = true;
    private string _localBridgeHost = "127.0.0.1";
    private int _localBridgePort = 3128;
    private ProxyBridgeMode _bridgeMode = ProxyBridgeMode.LocalListener;
    private bool _useSystemProxyForHttp;

    public MainWindowViewModel()
    {
        var appDataPath = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var settingsPath = Path.Combine(appDataPath, "ProxyClient", "settings.json");
        _settingsStore = new JsonAppSettingsStore(settingsPath);
        _profileService = new ProxyProfileService(_settingsStore);

        _appSettings = _settingsStore.Load();
        Profiles = new ObservableCollection<ProxyProfile>();
        ConnectCommand = new RelayCommand(async _ => await ConnectAsync(), _ => CanConnect);
        DisconnectCommand = new RelayCommand(async _ => await DisconnectAsync(), _ => CanDisconnect);
        SaveProfileCommand = new RelayCommand(async _ => await SaveProfileAsync(), _ => CanSaveProfile);
        NewProfileCommand = new RelayCommand(_ => NewProfile(), _ => !IsBusy);
        DeleteProfileCommand = new RelayCommand(async _ => await DeleteSelectedProfileAsync(), _ => CanDeleteProfile);
        RetryCommand = new RelayCommand(async _ => await RetryAsync(), _ => CanRetry);
        LoadProfiles();
        LoadSettings();
    }

    public ObservableCollection<ProxyProfile> Profiles { get; }

    public string ConnectionName
    {
        get => _connectionName;
        set
        {
            if (SetProperty(ref _connectionName, value))
            {
                UpdateCommandStates();
            }
        }
    }

    public string ServerHost
    {
        get => _serverHost;
        set
        {
            if (SetProperty(ref _serverHost, value))
            {
                UpdateCommandStates();
            }
        }
    }

    public string Port
    {
        get => _port;
        set
        {
            if (SetProperty(ref _port, value))
            {
                UpdateCommandStates();
            }
        }
    }

    public string Username
    {
        get => _username;
        set
        {
            if (SetProperty(ref _username, value))
            {
                UpdateCommandStates();
            }
        }
    }

    public string Password
    {
        get => _password;
        set
        {
            if (SetProperty(ref _password, value))
            {
                UpdateCommandStates();
            }
        }
    }

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    public bool StatusIsError
    {
        get => _statusIsError;
        set => SetProperty(ref _statusIsError, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (SetProperty(ref _isBusy, value))
            {
                UpdateCommandStates();
            }
        }
    }

    public ProxyConnectionState ConnectionState
    {
        get => _connectionState;
        set
        {
            if (SetProperty(ref _connectionState, value))
            {
                OnPropertyChanged(nameof(CanDisconnect));
                UpdateCommandStates();
            }
        }
    }

    public bool CanConnect => !IsBusy && !string.IsNullOrWhiteSpace(ServerHost) && int.TryParse(Port, out var port) && port is >= 1 and <= 65535;

    public bool CanDisconnect => !IsBusy && (_connectionManager is not null) && ConnectionState is ProxyConnectionState.Connecting or ProxyConnectionState.Connected;

    public bool CanRetry => !IsBusy && ConnectionState == ProxyConnectionState.Failed;

    public bool CanSaveProfile => !IsBusy && !string.IsNullOrWhiteSpace(ConnectionName) && !string.IsNullOrWhiteSpace(ServerHost) && int.TryParse(Port, out var portValue) && portValue is >= 1 and <= 65535;

    public bool CanDeleteProfile => !IsBusy && SelectedProfile is not null;

    public string ConnectionLog
    {
        get => _connectionLog;
        set => SetProperty(ref _connectionLog, value);
    }

    public ProxyProfile? SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (SetProperty(ref _selectedProfile, value))
            {
                if (value is not null)
                {
                    ApplyProfile(value);
                }
            }
        }
    }

    public bool EnableLocalBridge
    {
        get => _enableLocalBridge;
        set
        {
            if (SetProperty(ref _enableLocalBridge, value))
            {
                _appSettings.EnableLocalBridge = value;
                SaveSettings();
            }
        }
    }

    public string LocalBridgeHost
    {
        get => _localBridgeHost;
        set
        {
            if (SetProperty(ref _localBridgeHost, value))
            {
                _appSettings.LocalBridgeHost = value;
                SaveSettings();
            }
        }
    }

    public int LocalBridgePort
    {
        get => _localBridgePort;
        set
        {
            if (SetProperty(ref _localBridgePort, value))
            {
                _appSettings.LocalBridgePort = value;
                SaveSettings();
            }
        }
    }

    public ProxyBridgeMode BridgeMode
    {
        get => _bridgeMode;
        set
        {
            if (SetProperty(ref _bridgeMode, value))
            {
                _appSettings.BridgeMode = value;
                SaveSettings();
            }
        }
    }

    public bool UseSystemProxyForHttp
    {
        get => _useSystemProxyForHttp;
        set
        {
            if (SetProperty(ref _useSystemProxyForHttp, value))
            {
                _appSettings.UseSystemProxyForHttp = value;
                SaveSettings();
            }
        }
    }

    public ICommand ConnectCommand { get; }

    public ICommand DisconnectCommand { get; }

    public ICommand SaveProfileCommand { get; }

    public ICommand NewProfileCommand { get; }

    public ICommand DeleteProfileCommand { get; }

    public ICommand RetryCommand { get; }

    private void LoadProfiles()
    {
        Profiles.Clear();

        var profiles = _profileService.LoadProfiles();
        foreach (var profile in profiles)
        {
            Profiles.Add(profile);
        }

        if (Profiles.Count > 0)
        {
            SelectedProfile = Profiles[0];
        }
        else
        {
            SelectedProfile = null;
        }

        UpdateCommandStates();
    }

    private void LoadSettings()
    {
        _appSettings = _settingsStore.Load();
        EnableLocalBridge = _appSettings.EnableLocalBridge;
        LocalBridgeHost = _appSettings.LocalBridgeHost;
        LocalBridgePort = _appSettings.LocalBridgePort;
        BridgeMode = _appSettings.BridgeMode;
        UseSystemProxyForHttp = _appSettings.UseSystemProxyForHttp;
    }

    private void SaveSettings()
    {
        _settingsStore.Save(_appSettings);
    }

    private void ApplyProfile(ProxyProfile profile)
    {
        ConnectionName = profile.Name;
        ServerHost = profile.Host;
        Port = profile.Port.ToString();
        Username = profile.Username ?? string.Empty;
        Password = string.Empty;
        StatusText = $"Загружено подключение: {profile.Name}";
        StatusIsError = false;
        UpdateCommandStates();
    }

    private void UpdateCommandStates()
    {
        ((RelayCommand)ConnectCommand).RaiseCanExecuteChanged();
        ((RelayCommand)DisconnectCommand).RaiseCanExecuteChanged();
        ((RelayCommand)SaveProfileCommand).RaiseCanExecuteChanged();
        ((RelayCommand)DeleteProfileCommand).RaiseCanExecuteChanged();
        ((RelayCommand)RetryCommand).RaiseCanExecuteChanged();
        ((RelayCommand)NewProfileCommand).RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(CanConnect));
        OnPropertyChanged(nameof(CanDisconnect));
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(CanSaveProfile));
        OnPropertyChanged(nameof(CanDeleteProfile));
    }

    private ProxyProfile CreateProfileFromForm()
    {
        var profile = new ProxyProfile
        {
            Id = SelectedProfile?.Id ?? Guid.NewGuid(),
            Name = string.IsNullOrWhiteSpace(ConnectionName) ? "HTTP Proxy" : ConnectionName.Trim(),
            Protocol = ProxyProtocol.HttpConnect,
            Host = ServerHost.Trim(),
            Port = int.Parse(Port),
            UseAuthentication = !string.IsNullOrWhiteSpace(Username) || !string.IsNullOrWhiteSpace(Password),
            Username = string.IsNullOrWhiteSpace(Username) ? null : Username.Trim(),
            CredentialKey = string.IsNullOrWhiteSpace(Password) ? null : $"proxy:{ConnectionName}"
        };

        return profile;
    }

    private void NewProfile()
    {
        SelectedProfile = null;
        ConnectionName = "HTTP Proxy";
        ServerHost = string.Empty;
        Port = "8080";
        Username = string.Empty;
        Password = string.Empty;
        StatusText = "Создан новый профиль.";
        StatusIsError = false;
        UpdateCommandStates();
    }

    private async Task SaveProfileAsync()
    {
        if (IsBusy)
        {
            return;
        }

        var profile = CreateProfileFromForm();
        if (!profile.IsValid())
        {
            StatusText = "Профиль заполнен некорректно.";
            StatusIsError = true;
            return;
        }

        if (!string.IsNullOrWhiteSpace(profile.CredentialKey) && !string.IsNullOrWhiteSpace(Password))
        {
            _secretStore.SetSecret(profile.CredentialKey, Password);
        }

        _profileService.SaveProfile(profile);
        LoadProfiles();
        SelectedProfile = Profiles.FirstOrDefault(x => x.Id == profile.Id) ?? Profiles.LastOrDefault();
        StatusText = $"Профиль сохранён: {profile.Name}";
        StatusIsError = false;
        await Task.CompletedTask;
    }

    private async Task DeleteSelectedProfileAsync()
    {
        if (SelectedProfile is null)
        {
            return;
        }

        var profile = SelectedProfile;
        var settings = _settingsStore.Load();
        settings.Profiles.RemoveAll(x => x.Id == profile.Id);
        _settingsStore.Save(settings);
        Profiles.Remove(profile);

        if (Profiles.Count > 0)
        {
            SelectedProfile = Profiles[0];
        }
        else
        {
            SelectedProfile = null;
            NewProfile();
        }

        StatusText = $"Профиль удалён: {profile.Name}";
        StatusIsError = false;
        await Task.CompletedTask;
    }

    public async Task RetryAsync()
    {
        if (!CanRetry)
        {
            return;
        }

        await ConnectAsync();
    }

    public async Task ConnectAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (!int.TryParse(Port, out var port) || port is < 1 or > 65535)
        {
            StatusText = "Порт должен быть указан в диапазоне 1-65535.";
            StatusIsError = true;
            return;
        }

        if (string.IsNullOrWhiteSpace(ServerHost))
        {
            StatusText = "Укажите IP или hostname сервера.";
            StatusIsError = true;
            return;
        }

        var profile = new ProxyProfile
        {
            Name = string.IsNullOrWhiteSpace(ConnectionName) ? "HTTP Proxy" : ConnectionName.Trim(),
            Protocol = ProxyProtocol.HttpConnect,
            Host = ServerHost.Trim(),
            Port = port,
            UseAuthentication = !string.IsNullOrWhiteSpace(Username) || !string.IsNullOrWhiteSpace(Password),
            Username = string.IsNullOrWhiteSpace(Username) ? null : Username.Trim(),
            CredentialKey = string.IsNullOrWhiteSpace(Password) ? null : $"proxy:{ConnectionName}"
        };

        if (!profile.IsValid())
        {
            StatusText = "Профиль прокси заполнен некорректно.";
            StatusIsError = true;
            return;
        }

        if (!string.IsNullOrWhiteSpace(profile.CredentialKey) && !string.IsNullOrWhiteSpace(Password))
        {
            _secretStore.SetSecret(profile.CredentialKey, Password);
        }

        IsBusy = true;
        UpdateCommandStates();
        StatusText = "Сохранение профиля и установка соединения...";
        StatusIsError = false;

        try
        {
            _profileService.SaveProfile(profile);
            LoadProfiles();

            _connectionManager = new ProxyConnectionManager(
                () => new HttpConnectProxyConnection(_secretStore),
                new ProxyConnectionOptions
                {
                    RetryCount = 2,
                    RetryDelayMilliseconds = 500,
                    TimeoutSeconds = 15
                });

            _connectionManager.StateChanged += (_, args) =>
            {
                ConnectionState = args.State;
                StatusText = args.Message ?? "Статус соединения обновлён.";
                StatusIsError = args.State == ProxyConnectionState.Failed;
                ConnectionLog = string.Join(Environment.NewLine, _connectionManager.Log);
                OnPropertyChanged(nameof(CanDisconnect));
            };

            _connectionManager.ErrorOccurred += (_, args) =>
            {
                var error = args.Error;
                StatusText = $"{error.Category}: {error.Message}";
                StatusIsError = true;
                ConnectionLog = string.Join(Environment.NewLine, _connectionManager.Log);
                if (!string.IsNullOrWhiteSpace(error.ExceptionDetails))
                {
                    ConnectionLog = string.Join(Environment.NewLine, new[]
                    {
                        ConnectionLog,
                        $"[{error.TimestampUtc:O}] {error.Component} [{error.Phase}] {error.ExceptionType}: {error.ExceptionDetails}"
                    }.Where(line => !string.IsNullOrWhiteSpace(line)));
                }
            };

            var connection = new HttpConnectProxyConnection(_secretStore);
            connection.StateChanged += (_, args) =>
            {
                ConnectionState = args.State;
                StatusText = args.Message ?? "CONNECT handshake status updated.";
                StatusIsError = args.State == ProxyConnectionState.Failed;
                ConnectionLog = string.Join(Environment.NewLine, connection.DiagnosticLog);
            };

            connection.ErrorOccurred += (_, args) =>
            {
                var error = args.Error;
                StatusText = $"{error.Category}: {error.Message}";
                StatusIsError = true;
                ConnectionLog = string.Join(Environment.NewLine, connection.DiagnosticLog);
                if (!string.IsNullOrWhiteSpace(error.ExceptionDetails))
                {
                    ConnectionLog = string.Join(Environment.NewLine, new[]
                    {
                        ConnectionLog,
                        $"[{error.TimestampUtc:O}] {error.Component} [{error.Phase}] {error.ExceptionType}: {error.ExceptionDetails}"
                    }.Where(line => !string.IsNullOrWhiteSpace(line)));
                }
            };

            await connection.ConnectAsync(profile);
            _connectionManager = new ProxyConnectionManager(() => connection, new ProxyConnectionOptions { RetryCount = 0, TimeoutSeconds = 15 });
            _connectionManager.StateChanged += (_, args) =>
            {
                ConnectionState = args.State;
                StatusText = args.Message ?? "Статус соединения обновлён.";
                StatusIsError = args.State == ProxyConnectionState.Failed;
                ConnectionLog = string.Join(Environment.NewLine, _connectionManager.Log);
            };

            await _connectionManager.ConnectAsync(profile);

            ConnectionLog = string.Join(Environment.NewLine, _connectionManager.Log);
            ConnectionState = _connectionManager.State;
            StatusText = $"Подключено: {profile.Name} ({profile.Host}:{profile.Port})";
            StatusIsError = false;
            OnPropertyChanged(nameof(CanDisconnect));
        }
        catch (Exception ex)
        {
            ConnectionState = ProxyConnectionState.Failed;
            var normalized = ProxyRuntimeErrorInfo.Create(
                ProxyErrorCategory.ConnectionFailed,
                "MainWindowViewModel",
                "connect",
                ex,
                ex.Message);
            StatusText = $"{normalized.Category}: {normalized.Message}";
            StatusIsError = true;
            ConnectionLog = _connectionManager is null ? "Ошибка соединения." : string.Join(Environment.NewLine, _connectionManager.Log);
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(CanDisconnect));
        }
    }

    public async Task DisconnectAsync()
    {
        if (_connectionManager is null)
        {
            return;
        }

        IsBusy = true;
        UpdateCommandStates();
        try
        {
            await _connectionManager.DisconnectAsync();
            ConnectionState = ProxyConnectionState.Disconnected;
            StatusText = "Соединение закрыто.";
            StatusIsError = false;
            ConnectionLog = string.Join(Environment.NewLine, _connectionManager.Log);
        }
        catch (Exception ex)
        {
            StatusText = ex.Message;
            StatusIsError = true;
        }
        finally
        {
            IsBusy = false;
            UpdateCommandStates();
            OnPropertyChanged(nameof(CanDisconnect));
        }
    }
}
