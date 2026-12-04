using System.Text.Json;
using RetroHub.Sync;

namespace RetroHub.App;

public sealed class SecureCredentialStore : ICredentialStore
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _peers = new(StringComparer.Ordinal);
    private bool _fileStore;
    private readonly object _fileGate = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _internet = new(StringComparer.Ordinal);

    public async Task<string?> ReadInternetSecretAsync(string name)
    {
        if (_internet.TryGetValue(name, out var cached)) return cached;
        if (_fileStore) return null;
        string? value = await SecureStorage.GetAsync("tailcat-" + name);
        if (value is not null) _internet[name] = value;
        return value;
    }

    public async Task WriteInternetSecretAsync(string name, string value)
    {
        _internet[name] = value;
        if (_fileStore) { SaveFile(); return; }
        try { await SecureStorage.SetAsync("tailcat-" + name, value); }
        catch (Exception ex) when (KeychainUnavailable(ex)) { _fileStore = true; SaveFile(); }
    }

    public string LocalDeviceId { get; private set; } = "";
    public string LocalCredential { get; private set; } = "";
    public string LocalSigningKey { get; private set; } = "";
    public string ScreenScraperUser { get; private set; } = "";
    public string ScreenScraperPassword { get; private set; } = "";
    public string ScreenScraperDeveloperId { get; private set; } = "";
    public string ScreenScraperDeveloperPassword { get; private set; } = "";

    public async Task LoadAsync()
    {
        try
        {
            await LoadKeychainAsync();
        }
        catch (Exception ex) when (KeychainUnavailable(ex))
        {
            _fileStore = true;
            LoadFile();
            if (LocalDeviceId.Length == 0)
                LocalDeviceId = Guid.NewGuid().ToString("N");
            if (LocalCredential.Length == 0)
                LocalCredential = RequestSigning.NewCredential();
            SaveFile();
        }
        if (!_fileStore)
        {
            try
            {
                LocalSigningKey = await SecureStorage.GetAsync("device-signing-key") ?? "";
                if (LocalSigningKey.Length == 0)
                { LocalSigningKey = DeviceIdentity.Create(); await SecureStorage.SetAsync("device-signing-key", LocalSigningKey); }
            }
            catch (Exception ex) when (KeychainUnavailable(ex)) { _fileStore = true; }
        }
        if (_fileStore)
        { if (LocalSigningKey.Length == 0) LocalSigningKey = DeviceIdentity.Create(); SaveFile(); }
    }

    public async Task RememberPeerAsync(string deviceId, string credential, CancellationToken ct = default)
    {
        _peers[deviceId] = credential;
        if (_fileStore)
        {
            SaveFile();
            return;
        }
        try
        {
            await SecureStorage.SetAsync("peer-" + deviceId, credential);
            await SecureStorage.SetAsync("peer-index", string.Join(',', _peers.Keys));
        }
        catch (Exception ex) when (KeychainUnavailable(ex))
        {
            _fileStore = true;
            SaveFile();
        }
    }

    public bool TryGetPeer(string deviceId, out string credential) => _peers.TryGetValue(deviceId, out credential!);

    public async Task RevokeAsync(string deviceId, CancellationToken ct = default)
    {
        _internet.TryRemove("peer-" + deviceId, out _);
        if (!_fileStore) SecureStorage.Remove("tailcat-peer-" + deviceId);
        _peers.TryRemove(deviceId, out _);
        if (_fileStore)
        {
            SaveFile();
            return;
        }
        try
        {
            SecureStorage.Remove("peer-" + deviceId);
            await SecureStorage.SetAsync("peer-index", string.Join(',', _peers.Keys));
        }
        catch (Exception ex) when (KeychainUnavailable(ex))
        {
            _fileStore = true;
            SaveFile();
        }
    }

    private async Task LoadKeychainAsync()
    {
        LocalDeviceId = await SecureStorage.GetAsync("device-id") ?? "";
        if (LocalDeviceId.Length == 0)
        {
            LocalDeviceId = Guid.NewGuid().ToString("N");
            await SecureStorage.SetAsync("device-id", LocalDeviceId);
        }
        LocalCredential = await SecureStorage.GetAsync("device-credential") ?? "";
        if (LocalCredential.Length == 0)
        {
            LocalCredential = RequestSigning.NewCredential();
            await SecureStorage.SetAsync("device-credential", LocalCredential);
        }
        ScreenScraperUser = await SecureStorage.GetAsync("ss-user") ?? "";
        ScreenScraperPassword = await SecureStorage.GetAsync("ss-password") ?? "";
        ScreenScraperDeveloperId = await SecureStorage.GetAsync("ss-devid") ?? "";
        ScreenScraperDeveloperPassword = await SecureStorage.GetAsync("ss-devpassword") ?? "";
        var index = await SecureStorage.GetAsync("peer-index") ?? "";
        foreach (var id in index.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var secret = await SecureStorage.GetAsync("peer-" + id);
            if (!string.IsNullOrEmpty(secret))
                _peers[id] = secret;
        }
    }

    private static bool KeychainUnavailable(Exception ex) =>
        ex.Message.Contains("MissingEntitlement", StringComparison.Ordinal);

    private static string CredentialPath =>
        Path.Combine(FileSystem.Current.AppDataDirectory, "credentials.json");

    private void LoadFile()
    {
        if (!File.Exists(CredentialPath))
            return;
        var saved = JsonSerializer.Deserialize<SavedCredentials>(File.ReadAllText(CredentialPath));
        if (saved is null)
            return;
        LocalDeviceId = saved.LocalDeviceId;
        LocalCredential = saved.LocalCredential;
        LocalSigningKey = saved.LocalSigningKey;
        ScreenScraperUser = saved.ScreenScraperUser;
        ScreenScraperPassword = saved.ScreenScraperPassword;
        ScreenScraperDeveloperId = saved.ScreenScraperDeveloperId;
        ScreenScraperDeveloperPassword = saved.ScreenScraperDeveloperPassword;
        _peers.Clear();
        foreach (var pair in saved.Internet) _internet[pair.Key] = pair.Value;
        foreach (var pair in saved.Peers)
            _peers[pair.Key] = pair.Value;
    }

    private void SaveFile()
    {
        lock (_fileGate)
        {
        Directory.CreateDirectory(FileSystem.Current.AppDataDirectory);
        var saved = new SavedCredentials
        {
            LocalDeviceId = LocalDeviceId,
            LocalCredential = LocalCredential,
            LocalSigningKey = LocalSigningKey,
            ScreenScraperUser = ScreenScraperUser,
            ScreenScraperPassword = ScreenScraperPassword,
            ScreenScraperDeveloperId = ScreenScraperDeveloperId,
            ScreenScraperDeveloperPassword = ScreenScraperDeveloperPassword,
            Peers = new Dictionary<string, string>(_peers),
            Internet = new Dictionary<string, string>(_internet)
        };
        string temporary = CredentialPath + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(saved));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(temporary, CredentialPath, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }

    private sealed class SavedCredentials
    {
        public Dictionary<string, string> Internet { get; set; } = new();
        public string LocalDeviceId { get; set; } = "";
        public string LocalCredential { get; set; } = "";
        public string LocalSigningKey { get; set; } = "";
        public string ScreenScraperUser { get; set; } = "";
        public string ScreenScraperPassword { get; set; } = "";
        public string ScreenScraperDeveloperId { get; set; } = "";
        public string ScreenScraperDeveloperPassword { get; set; } = "";
        public Dictionary<string, string> Peers { get; set; } = new();
    }

    public async Task SaveScreenScraperAsync(string userName, string password, string developerId, string developerPassword)
    {
        ScreenScraperUser = userName.Trim();
        ScreenScraperPassword = password;
        ScreenScraperDeveloperId = developerId.Trim();
        ScreenScraperDeveloperPassword = developerPassword;
        if (_fileStore)
        {
            SaveFile();
            return;
        }
        try
        {
            await StoreSecretAsync("ss-user", ScreenScraperUser);
            await StoreSecretAsync("ss-password", ScreenScraperPassword);
            await StoreSecretAsync("ss-devid", ScreenScraperDeveloperId);
            await StoreSecretAsync("ss-devpassword", ScreenScraperDeveloperPassword);
        }
        catch (Exception ex) when (KeychainUnavailable(ex))
        {
            _fileStore = true;
            SaveFile();
        }
    }

    static async Task StoreSecretAsync(string key, string value)
    {
        if (value.Length == 0)
        {
            SecureStorage.Remove(key);
            return;
        }
        await SecureStorage.SetAsync(key, value);
    }
}
