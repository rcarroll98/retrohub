#if RETROHUB_XENDROID
using Android.OS;
using Android.App;
using Android.Content;
using RetroHub.Sync;
using System.Security.Cryptography;

namespace RetroHub.App;

// The native player exits with its process. Keep the catalog, state validation,
// and paired-device sync in the main app, where the other emulators use them.
sealed class AndroidXbox360States : Handler, IStateEmulator
{
    const int Ready = 1, Save = 2, List = 3, Load = 4, Sync = 5, NativeResult = 6, PrepareNormal = 7;
    const int SaveFile = 10, LoadFile = 11, Status = 12, Choices = 13, SyncStatus = 14, NormalPrepared = 15;

    readonly AppState _state;
    readonly string _gameId;
    readonly bool _resumeLatest;
    readonly StateCapture _capture;
    readonly Lazy<string> _coreBuild;
    Messenger? _player;
    TaskCompletionSource<string?>? _nativeResult;
    GameStateRecord[] _choices = [];
    Xbox360GameSave? _normalSave;
    string? _normalStatus;
    int _nativeSequence;
    bool _closed;

    internal Messenger Endpoint { get; }
    public EmulatorEngine Engine => EmulatorEngine.Xbox360;
    public string StateFileExtension => ".xsav";
    public string StateCoreBuild => _coreBuild.Value;

    internal AndroidXbox360States(AppState state, string gameId, string gamePath, bool resumeLatest)
        : base(Looper.MainLooper!)
    {
        _state = state;
        _gameId = gameId;
        _resumeLatest = resumeLatest;
        _coreBuild = new(() =>
        {
            var nativeDirectory = Android.App.Application.Context.ApplicationInfo?.NativeLibraryDir
                ?? throw new IOException("The Xendroid+ core is unavailable.");
            using var library = File.OpenRead(Path.Combine(nativeDirectory, "libe.so"));
            return Convert.ToHexString(SHA256.HashData(library)).ToLowerInvariant();
        });
        var directory = Path.Combine(FileSystem.Current.AppDataDirectory, "xbox360", "savestates");
        string? rom = state.Catalog!.GameFileHash(gameId);
        var indexed = rom is null ? null : state.Catalog.IndexedFile(rom);
        _capture = new StateCapture(this, state.Catalog, state.Files!, gameId, gamePath, directory,
            openGame: gamePath.StartsWith("content://", StringComparison.OrdinalIgnoreCase)
                ? () => AndroidGameLibrary.Open(gamePath) : null,
            indexedGame: indexed);
        Endpoint = new Messenger(this);
    }

    public override void HandleMessage(Message message)
    {
        if (_closed || message.SendingUid != Android.OS.Process.MyUid()) return;
        if (message.What == NativeResult)
        {
            if (message.Arg1 == _nativeSequence)
                _nativeResult?.TrySetResult(message.Data?.GetString("text"));
            return;
        }
        _player ??= message.ReplyTo;
        if (message.What == PrepareNormal)
        {
            var data = message.Data;
            _ = PrepareNormalAsync(data?.GetString("title") ?? "", data?.GetString("profile") ?? "");
            return;
        }
        _ = HandleAsync(message.What, message.Arg1);
    }

    async Task HandleAsync(int operation, int selection)
    {
        try
        {
            switch (operation)
            {
                case Ready:
                    var id = _state.Catalog!.GameFileHash(_gameId);
                    var hasState = _resumeLatest && id is not null && await Task.Run(() => ShouldResumeState(id));
                    var resumed = hasState ? await Task.Run(_capture.ResumeLatestAsync) : null;
                    Send(Status, resumed is null ? 0 : 1, resumed is null ? _normalStatus : "Latest state loaded.");
                    break;
                case Save:
                    var saved = await Task.Run(_capture.SaveAsync);
                    Send(Status, text: $"State saved at {saved.CreatedAt.ToLocalTime():t}. Syncing in the background…");
                    _ = SyncAsync();
                    break;
                case List:
                    _choices = await Task.Run(async () => (await _capture.AvailableAsync()).Take(20).ToArray());
                    Send(Choices, labels: _choices.Select(s =>
                        $"{s.CreatedAt.ToLocalTime():g} · {(s.AuthorDeviceId == _state.Catalog!.DeviceId ? "This device" : "Paired device")}").ToArray());
                    break;
                case Load when selection >= 0 && selection < _choices.Length:
                    await Task.Run(() => _capture.LoadAsync(_choices[selection]));
                    Send(Status, 1, "State loaded.");
                    break;
                case Sync:
                    bool captured = _normalSave is not null && await Task.Run(_normalSave.Capture);
                    Send(Status, text: captured ? "In-game save captured. Syncing in the background…"
                        : "No in-game save found. Save inside the game first, then sync again.");
                    _ = SyncAsync();
                    break;
                default:
                    Send(Status, text: "Choose a saved state again.");
                    break;
            }
        }
        catch (Exception ex)
        {
            string prefix = operation switch
            {
                Save => "State could not be saved. ",
                Sync => "In-game save could not be synced. ",
                _ => "State could not be loaded. "
            };
            Send(Status, operation == Ready ? 2 : 0, prefix + ex.Message);
        }
    }

    bool ShouldResumeState(string rom)
    {
        var catalog = _state.Catalog!;
        var state = catalog.GameStates(rom, Engine, StateCoreBuild).FirstOrDefault();
        if (state is null) return false;
        var normalTip = catalog.SingleTip(_gameId, includeMatchingGames: true);
        var normal = catalog.UnifiedSnapshots(_gameId).FirstOrDefault(s => s.Id == normalTip);
        return normal is null || !DateTimeOffset.TryParse(normal.CreatedAt, out var time) || time < state.CreatedAt;
    }

    async Task PrepareNormalAsync(string title, string profile)
    {
        try
        {
            var root = Path.Combine(FileSystem.Current.AppDataDirectory, "xbox360");
            _normalSave = new Xbox360GameSave(root, title, profile, _state.Files!, _state.Catalog!, _gameId);
            if (await Task.Run(_normalSave.Prepare)) _normalStatus = "Latest in-game save restored.";
        }
        catch (Exception ex) { _normalStatus = "In-game save was kept on this device. " + ex.Message; }
        Send(NormalPrepared);
    }

    internal async Task SyncNormalSaveOnExitAsync()
    {
        if (_normalSave is null) return;
        try
        {
            await Task.Run(_normalSave.Capture);
            _ = SyncAsync();
        }
        catch (Exception ex)
        {
            Android.Util.Log.Warn("RetroHubXbox360", "Could not sync the in-game save after exit: " + ex.Message);
        }
    }

    async Task SyncAsync()
    {
        try
        {
            await _state.SyncAllAsync();
            Send(SyncStatus, text: _state.SaveSyncText(_gameId));
        }
        catch (Exception ex) { Send(SyncStatus, text: "Sync pending. " + ex.Message); }
    }

    public Task SaveStateAsync(string path) => RunNativeAsync(SaveFile, path);
    public Task LoadStateAsync(string path) => RunNativeAsync(LoadFile, path);

    async Task RunNativeAsync(int operation, string path)
    {
        // StateCapture runs off the UI thread. Use the controller's looper
        // to serialize native requests and replies with activity shutdown.
        var pending = await MainThread.InvokeOnMainThreadAsync(() =>
        {
            if (_closed || _player is null) throw new IOException("The Xbox 360 game has closed.");
            var result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _nativeResult = result;
            if (!Send(operation, ++_nativeSequence, path))
                result.TrySetException(new IOException("The Xbox 360 player could not be reached."));
            return result;
        });
        var error = await pending.Task.WaitAsync(TimeSpan.FromMinutes(2));
        if (error is not null) throw new IOException(error);
    }

    bool Send(int operation, int value = 0, string? text = null, string[]? labels = null)
    {
        if (_closed || _player is null) return false;
        using var message = Message.Obtain()!;
        message.What = operation;
        message.Arg1 = value;
        using var data = new Bundle();
        if (text is not null) data.PutString("text", text);
        if (labels is not null) data.PutStringArray("labels", labels);
        message.Data = data;
        try { _player.Send(message); return true; }
        catch (RemoteException) { return false; }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _closed = true;
            _nativeResult?.TrySetException(new IOException("The Xbox 360 game has closed."));
            Endpoint.Dispose();
        }
        base.Dispose(disposing);
    }
}

// A foreground game activity keeps its bound save host out of Android's cached
// process pool while it is using the main app's catalog and peer connection.
[Service(Name = "local.retrohub.emulation.Xbox360SaveHostService", Exported = false)]
public sealed class Xbox360SaveHostService : Service
{
    public override IBinder OnBind(Intent? intent) => new Binder();
}
#endif
