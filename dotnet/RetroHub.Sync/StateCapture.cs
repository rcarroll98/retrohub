namespace RetroHub.Sync;

public interface IStateEmulator
{
    EmulatorEngine Engine { get; }
    string StateCoreBuild { get; }
    string StateFileExtension => ".state";
    bool CanLoadState(GameStateRecord state) => state.CoreBuild == StateCoreBuild;
    bool CanAttemptState(GameStateRecord state) => CanLoadState(state);
    Task SaveStateAsync(string path);
    Task LoadStateAsync(string path);
}

public sealed class StateCapture(IStateEmulator emulator, Catalog catalog, FileStore files,
    string gameId, string gamePath, string temporaryDirectory, string? verifiedContentHash=null,
    Func<Stream>? openGame = null, IndexedGameFile? indexedGame = null)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    // Only a caller that resolved the play file from this immutable content
    // store may provide its already-verified identity. External ROMs are hashed.
    private string? _romHash = verifiedContentHash is not null && files.HasStoredContent(verifiedContentHash)
        ? verifiedContentHash
        : indexedGame is not null && indexedGame.Path == gamePath && files.IsProviderFileAvailable?.Invoke(indexedGame) == true
            ? indexedGame.Hash : null;
    private string? _parentId;

    private async Task<string> RomHashAsync()
    {
        if (_romHash is not null)
            return _romHash;
        using var input = openGame?.Invoke() ?? File.OpenRead(gamePath);
        _romHash = Convert.ToHexString(await SHA256.HashDataAsync(input)).ToLowerInvariant();
        return _romHash;
    }

    public async Task<GameStateRecord> SaveAsync()
    {
        await _gate.WaitAsync();
        string? path = null;
        try
        {
            var build = emulator.StateCoreBuild; // Probe support before creating any files.
            var rom = await RomHashAsync();
            Directory.CreateDirectory(temporaryDirectory);
            path = Path.Combine(temporaryDirectory, Guid.NewGuid().ToString("N") + emulator.StateFileExtension);
            await emulator.SaveStateAsync(path);
            var size = new FileInfo(path).Length;
            if (size <= 0 || size > Catalog.MaxStateBytes)
                throw new IOException("The emulator state is empty or too large to sync.");
            var payload = await File.ReadAllBytesAsync(path);
            var hash = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
            var state = new GameStateRecord(Guid.NewGuid().ToString("N"), gameId, rom, emulator.Engine,
                build, hash, size, catalog.DeviceId, DateTimeOffset.UtcNow, _parentId);
            await Task.Run(() => catalog.StoreState(state, payload, files));
            _parentId = state.Id;
            return state;
        }
        finally
        {
            try
            {
                if (path is not null && File.Exists(path))
                    File.Delete(path);
            }
            finally { _gate.Release(); }
        }
    }

    public async Task<IReadOnlyList<GameStateRecord>> AvailableAsync(bool includeOtherDevices = false)
    {
        _ = emulator.StateCoreBuild;
        return catalog.GameStates(await RomHashAsync(), emulator.Engine, includeOtherDevices)
            .Where(s => includeOtherDevices ? emulator.CanAttemptState(s) : emulator.CanLoadState(s)).ToList();
    }

    public bool RequiresCompatibilityCheck(GameStateRecord state) => !emulator.CanLoadState(state);

    public async Task<bool> HasSavedStatesAsync()
        => catalog.GameStates(await RomHashAsync(),emulator.Engine,includeFamily:true).Count!=0;

    public async Task<GameStateRecord?> ResumeLatestAsync()
    {
        var latest = (await AvailableAsync()).FirstOrDefault();
        if (latest is null) return null;
        // LoadAsync verifies the bytes and compatibility again. Do not silently
        // roll back to an older state if the newest one cannot be restored.
        await LoadAsync(latest);
        return latest;
    }

    public async Task LoadAsync(GameStateRecord state, bool allowOtherDevice = false)
    {
        await _gate.WaitAsync();
        string? path = null;
        try
        {
            if (state.RomHash != await RomHashAsync()
                || !PortableStateCandidates.SameFamily(state.Engine, emulator.Engine)
                || !(allowOtherDevice ? emulator.CanAttemptState(state) : emulator.CanLoadState(state)))
                throw new InvalidDataException("This state belongs to a different game or emulator build.");
            var payload = await Task.Run(() => catalog.StatePayload(state.ContentHash));
            if (Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant() != state.ContentHash)
                throw new InvalidDataException("The saved state is damaged.");
            Directory.CreateDirectory(temporaryDirectory);
            path = Path.Combine(temporaryDirectory, Guid.NewGuid().ToString("N") + emulator.StateFileExtension);
            await File.WriteAllBytesAsync(path, payload);
            await emulator.LoadStateAsync(path);
            _parentId = state.Id;
        }
        finally
        {
            try
            {
                if (path is not null && File.Exists(path))
                    File.Delete(path);
            }
            finally { _gate.Release(); }
        }
    }
}
