using System.Net.Sockets;
using RetroHub.Sync;

namespace RetroHub.App;

public sealed partial class AppState
{
    private readonly SemaphoreSlim _syncGate = new(1, 1);
    private readonly SemaphoreSlim _scanGate = new(1, 1);
    private readonly SemaphoreSlim _servingGate = new(1, 1);
    private readonly SemaphoreSlim _initializeGate = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly SemaphoreSlim _metadataGate = new(1, 1);
    private MetadataWorker? _metadata;
#if WINDOWS
    private Task? _xbox360Artwork;
#endif
    public string MetadataStatus => _metadata?.Status ?? "Metadata queue is paused.";
    public async Task ConfigureMetadataAsync()
    {
        await EnsureAsync(); await _metadataGate.WaitAsync();
        try
        {
            if (_metadata is not null) { await _metadata.DisposeAsync(); _metadata = null; }
#if WINDOWS
            if (!_shutdown.IsCancellationRequested && Preferences.Get("metadataQueueEnabled", false) && Catalog is not null)
            {
                _metadata = new MetadataWorker(Catalog, () => LibraryChanged?.Invoke(), () => MainThread.InvokeOnMainThreadAsync(ControllerNavigation.CanSavePlayState));
                _metadata.Start();
            }
#endif
        }
        finally { _metadataGate.Release(); }
    }
    private CancellationTokenSource? _sharingLoop;
    public event Action? LibraryChanged;
    public const int PeerPort = 8740;
    public const int ProofPort = 8741;

    public SecureCredentialStore Credentials { get; } = new();
    public Catalog? Catalog { get; private set; }
    public FileStore? Files { get; private set; }
    public PeerNode? Node { get; private set; }
    public TailcatTransport? Internet { get; private set; }
    public string InternetStatus { get; private set; } = "Internet sync is off.";
    public ProofServer? Proof { get; private set; }
    public LocalPairing? LocalPairing { get; private set; }
    public LocalDiscovery? Discovery { get; private set; }
    public string? DiscoveryError { get; private set; }
#if ANDROID
    Android.Net.Wifi.WifiManager.MulticastLock? _multicastLock;
#endif
    public string? LastError { get; private set; }
    public DateTimeOffset? LastSync { get; private set; }
    public string? BiosSyncError { get; private set; }
    public string BiosSyncText => BiosSyncError ?? (Catalog?.BiosPackages().Count > 0
        ? "BIOS copies are available locally and sync with paired devices. Existing BIOS folder choices are kept."
        : "No BIOS files shared yet. Choose a PS2 or Xbox BIOS folder on one paired device.");
    public bool Ready { get; private set; }

    public string SaveSyncText(string gameId)
    {
        if (Catalog is null) return "Save status unavailable.";
        var latest = Catalog.UnifiedStates(gameId).FirstOrDefault();
        var snapshot = Catalog.UnifiedSnapshots(gameId).FirstOrDefault();
        var latestId = latest?.Id;
        if (snapshot is not null && DateTimeOffset.TryParse(snapshot.CreatedAt, out var snapshotAt)
            && (latest is null || snapshotAt > latest.CreatedAt))
            latestId = snapshot.Id;
        if (latestId is null) return "No save yet.";
        var peers = Catalog.ListPeers();
        if (peers.Count == 0) return "Saved locally · pair a device to sync.";
        var replicas = Catalog.Replicas(latestId).Where(r => peers.Any(p => p.DeviceId == r.PeerId)).ToArray();
        if (replicas.Length == 0)
            return "Saved locally · sync pending. Paired devices must be reachable.";
        var at = replicas.Max(r => r.ConfirmedAt).ToLocalTime();
        return replicas.Length == peers.Count
            ? $"Up to date on {replicas.Length} paired device(s) · confirmed {at:g}."
            : $"Synced to {replicas.Length} of {peers.Count} paired devices · confirmed {at:g}. Others pending.";
    }

    public async Task EnsureAsync()
    {
        if (Ready) return;
        await _initializeGate.WaitAsync(_shutdown.Token);
        try
        {
        if (Ready) return;
        await Credentials.LoadAsync();
        var root = FileSystem.Current.AppDataDirectory;
        Directory.CreateDirectory(root);
        string deviceId=Credentials.LocalDeviceId,deviceName=DeviceInfo.Current.Name;
        Catalog = await Task.Run(()=>Catalog.Open(Path.Combine(root, "retrohub.db"),deviceId,deviceName),_shutdown.Token);
#if WINDOWS
        if (Catalog.MetadataValue("bundledWikipedia") != WikipediaCatalogVersion)
        {
            try { await ImportWikipediaCatalogAsync(); }
            catch (Exception ex) when (ex is not OperationCanceledException) { WikipediaImportStatus = "Catalog import pending: " + ex.Message; }
        }
#endif
        SystemFolders.Bind(Catalog);
        Files = new FileStore(Path.Combine(root, "files"));
        SystemFolders.BindBios(Files);
        Files.FindIndexedFile = Catalog.IndexedFile;
#if ANDROID
        AndroidGameLibrary.Configure(Files);
#endif
        var dns = Preferences.Get("magicDns", "");
        string? nativeDirectory = null;
#if ANDROID
        nativeDirectory = Android.App.Application.Context.ApplicationInfo?.NativeLibraryDir;
#elif MACCATALYST
        nativeDirectory = Path.Combine(Foundation.NSBundle.MainBundle.BundlePath, "Contents", "MonoBundle");
#endif
        Internet = new TailcatTransport(Credentials.ReadInternetSecretAsync, Credentials.WriteInternetSecretAsync, nativeDirectory);
        // A second RetroHub, or a previous process that did not exit, already
        // owns the peer port. The library and the play page still work.
        try
        {
            Node = PeerNode.Start(new PeerNodeOptions
            {
                Catalog = Catalog,
                Files = Files,
                Credentials = Credentials,
                MagicDns = dns,
                Port = PeerPort,
                ChunkSize = 4 * 1024 * 1024,
                AutoDownloadGames = false,
                Internet = Internet,
                ListenOnAllInterfaces = true
            });
            if (string.IsNullOrWhiteSpace(Node.MagicDns) && Node.Bind is not null)
                Node.MagicDns = Node.Bind.Address.ToString();
        }
        catch (SocketException ex)
        {
            LastError = ex.Message;
        }
        try
        {
            Proof = ProofServer.Start(ProofPort);
        }
        catch (SocketException ex)
        {
            LastError = ex.Message;
        }
        Ready = true;
#if WINDOWS
        _xbox360Artwork = Task.Run(() => WikipediaCoverService.DownloadXbox360CatalogAsync(
            Catalog, () => LibraryChanged?.Invoke(), _shutdown.Token));
#endif
        _ = ConfigureMetadataAsync();
        StartLocalDiscovery();
        StartSharingLoop();
        if (Preferences.Get("internetSync", false)) _ = EnableInternetInBackgroundAsync();
        }
        finally { _initializeGate.Release(); }
    }

    public async Task ShutdownAsync()
    {
        _shutdown.Cancel();
#if WINDOWS
        if (_xbox360Artwork is not null)
            await _xbox360Artwork;
#endif
        await Downloads.DisposeAsync();
        await _metadataGate.WaitAsync();
        try { if (_metadata is not null) { await _metadata.DisposeAsync(); _metadata = null; } }
        finally { _metadataGate.Release(); }
        await _initializeGate.WaitAsync();
        try
        {
            await PauseServingAsync();
            await _syncGate.WaitAsync();
            try
            {
                await _scanGate.WaitAsync();
                try
                {
                    await _offlineImportGate.WaitAsync();
                    try { Catalog?.Dispose(); Ready=false; } finally { _offlineImportGate.Release(); }
                }
                finally { _scanGate.Release(); }
            }
            finally { _syncGate.Release(); }
        }
        finally { _initializeGate.Release(); }
    }

    public async Task EnableInternetAsync()
    {
        await EnsureAsync();
        if (Node?.Bind is null || Internet is null) throw new IOException("Local sync could not start. Close other RetroHub windows and retry.");
        InternetStatus = "Connecting internet sync…";
        try
        {
            await Internet.StartAsync(Node.Bind.Address.ToString(), Node.Port);
            Preferences.Set("internetSync", true);
            InternetStatus = "Internet sync is ready. Keep RetroHub open on both devices.";
        }
        catch { InternetStatus = "Internet sync could not connect. Check your connection and retry."; throw; }
    }

    async Task EnableInternetInBackgroundAsync()
    {
        try { await EnableInternetAsync(); }
        catch (Exception) { /* Local play and LAN sync remain available. */ }
        LibraryChanged?.Invoke();
    }

    public async Task DisableInternetAsync()
    {
        Preferences.Set("internetSync", false);
        if (Internet is not null) await Internet.DisposeAsync();
        InternetStatus = "Internet sync is off.";
    }

    public async Task ScanLibraryAsync(IReadOnlyList<string>? extraPaths = null)
    {
        if (Catalog is null || _shutdown.IsCancellationRequested)
            return;
#if ANDROID
        // Folder resolution can install synced BIOS files and wait for catalog
        // writes. A return to the library must never do that in a key event.
        var folders = await Task.Run(() => (Roots: SystemFolders.GameRoots(),
            Bios: SystemFolders.BiosDirectory(), XboxBios: SystemFolders.XboxBiosDirectory()));
        var roots = folders.Roots;
        var bios = folders.Bios;
        var xboxBios = folders.XboxBios;
#else
        var roots = SystemFolders.GameRoots();
        var bios = SystemFolders.BiosDirectory();
        var xboxBios = SystemFolders.XboxBiosDirectory();
#endif
        var catalog = Catalog;
        var extras = extraPaths?.ToArray();
        await _scanGate.WaitAsync(_shutdown.Token);
        try { await Task.Run(() =>
        {
            var direct = roots.Where(r => r.SystemName == "auto" && !r.Directory.StartsWith("content://", StringComparison.OrdinalIgnoreCase) && Directory.Exists(r.Directory))
                .SelectMany(r => Directory.EnumerateFiles(r.Directory, "*", SearchOption.TopDirectoryOnly)).Where(FolderLibrary.IsPlayable);
            FolderLibrary.Apply(catalog, ConsoleFolders.Expand(roots), bios, (extras ?? []).Concat(direct), xboxBios);
            LibraryIndex.Publish(catalog);
#if ANDROID
            AndroidGameLibrary.Scan(catalog, roots);
#endif
            if (Files is not null) catalog.RefreshGameAvailability(Files.Contains);
            catalog.RefreshDisplayNames();
        }); }
        finally { _scanGate.Release(); }
        LibraryChanged?.Invoke();
    }

    public async Task PauseServingAsync()
    {
        await _servingGate.WaitAsync();
        try
        {
        _sharingLoop?.Cancel(); _sharingLoop = null;
        if (Discovery is not null) await Discovery.DisposeAsync(); Discovery = null;
        if (LocalPairing is not null) await LocalPairing.DisposeAsync(); LocalPairing = null;
#if ANDROID
        if (_multicastLock?.IsHeld == true) _multicastLock.Release(); _multicastLock?.Dispose(); _multicastLock = null;
#endif
        if (Internet is not null) await Internet.DisposeAsync();
        if (Node is not null) await Node.StopListeningAsync();
        if (Proof is not null) await Proof.DisposeAsync();
        Proof = null;
        }
        finally { _servingGate.Release(); }
    }

    public void ResumeServing() => _ = ResumeServingAsync();
    async Task ResumeServingAsync()
    {
        await _servingGate.WaitAsync();
        try
        {
        Node?.StartListening();
        StartLocalDiscovery();
        Proof ??= ProofServer.Start(ProofPort);
        StartSharingLoop();
        if (Preferences.Get("internetSync", false)) _ = EnableInternetInBackgroundAsync();
        }
        catch (Exception ex) { LastError = ex.Message; }
        finally { _servingGate.Release(); }
    }
    void StartLocalDiscovery()
    {
        if (Node is null || Discovery is not null) return;
        try
        {
#if ANDROID
            var wifi = Android.App.Application.Context.GetSystemService(Android.Content.Context.WifiService) as Android.Net.Wifi.WifiManager;
            _multicastLock ??= wifi?.CreateMulticastLock("RetroHub nearby pairing");
            if (_multicastLock?.IsHeld != true) _multicastLock?.Acquire();
#endif
            LocalPairing ??= new LocalPairing(Node);
            Discovery = new LocalDiscovery(Credentials.LocalDeviceId, DeviceInfo.Current.Name,
                () => Node.Pairing.IsEnabled && Node.Pairing.UsesShortCode && Node.Pairing.Remaining() > TimeSpan.Zero, LocalPairing.Port);
            DiscoveryError = null;
        }
        catch (Exception ex) when (ex is SocketException or InvalidOperationException)
        { DiscoveryError = "Nearby pairing could not start. Close other RetroHub windows and retry."; }
    }

    public async Task StartNearbyPairingAsync()
    {
        await EnsureAsync(); StartLocalDiscovery();
        if (Discovery is null || LocalPairing is null) throw new IOException(DiscoveryError ?? "Nearby pairing is unavailable.");
        try { await EnableInternetAsync(); } catch (IOException) { /* Wi-Fi-only pairing remains available offline. */ }
        Node!.Pairing.Enable(TimeSpan.FromMinutes(2), shortCode: true);
    }

    public async Task PairNearbyAsync(NearbyDevice device, string code, CancellationToken ct)
    {
        await EnsureAsync();
        try { await EnableInternetAsync(); } catch (IOException) { }
        await RetroHub.Sync.LocalPairing.PairAsync(Node ?? throw new IOException("Sync is unavailable."), device, code, ct);
    }
    private void StartSharingLoop()
    {
        if (!Ready || _sharingLoop is not null) return;
        _sharingLoop = new(); _ = ShareWhileOpenAsync(_sharingLoop.Token);
    }
    private async Task ShareWhileOpenAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        int ticks = 0;
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                try
                {
                    if (++ticks % 4 == 0) await ScanLibraryAsync();
                    ct.ThrowIfCancellationRequested();
                    if (Preferences.Get("internetSync", false) && Internet?.Ready != true)
                        await EnableInternetInBackgroundAsync();
                    await SyncAllAsync();
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                catch (Exception ex) { LastError = ex.Message; LibraryChanged?.Invoke(); }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { LastError = ex.Message; }
    }

    public void SaveMagicDns(string value)
    {
        var dns = value.Trim();
        Preferences.Set("magicDns", dns);
        if (Node is not null) Node.MagicDns = dns;
    }

    public async Task SyncAllAsync()
    {
        if (Node is null || Catalog is null || _shutdown.IsCancellationRequested) return;
        await _syncGate.WaitAsync(_shutdown.Token);
        try
        {
        // Peer imports include hashing and database writes. Do not resume
        // that work on Android's UI synchronization context during gameplay.
        await Task.Run(async () =>
        {
        if (Files is not null)
        {
            BiosSyncError = null;
            foreach (var system in new[] { LibrarySystem.PlayStation2Bios, LibrarySystem.XboxBios })
            {
                try { BiosSync.Publish(Catalog, Files, system == LibrarySystem.PlayStation2Bios ? "ps2" : "xbox", SystemFolders.DirectoryForPlay(system)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { BiosSyncError = SystemFolders.Name(system) + " sync: " + ex.Message; }
            }
        }
        foreach (var peer in Catalog.ListPeers())
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
                timeout.CancelAfter(InternetPeer.IsHost(peer.MagicDns) ? TimeSpan.FromMinutes(10) : TimeSpan.FromMinutes(3));
                await Node.SyncWithAsync(peer.DeviceId, timeout.Token);
                LastError = null;
            }
            catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                LastError = ex.Message;
                Catalog.UpdatePeerConnection(peer, "unreachable");
            }
        }
        LastSync = DateTimeOffset.Now;
        if (Files is not null) Catalog.RefreshGameAvailability(Files.Contains);
        });
        }
        finally { _syncGate.Release(); }
        LibraryChanged?.Invoke();
    }

    public async Task DownloadGameAsync(string gameId, IProgress<FileDownloadProgress>? progress, CancellationToken ct)
    {
        await EnsureAsync();
        await Task.Run(async()=>
        {
        if (Catalog is null || Files is null || Node is null) throw new IOException("Device sharing is unavailable.");
        string hash = Catalog.GameFileHash(gameId) ?? throw new IOException("Game is not in the shared library.");
        if (!Identifiers.IsSha256(hash)) throw new IOException("The source device must finish indexing this game.");
        if (Files.Contains(hash)) { Catalog.MarkGameDownloaded(gameId); return; }
        Exception? last = null;
        var owners=Catalog.GameDevices(gameId).Where(d=>!d.Local).ToDictionary(d=>d.DeviceId);
        foreach (var peer in Catalog.ListPeers().OrderByDescending(p=>owners.TryGetValue(p.DeviceId,out var copy)&&copy.Confirmed)
            .ThenByDescending(p=>owners.TryGetValue(p.DeviceId,out var copy)&&copy.Status=="Online"))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await Node.DownloadAsync(peer.MagicDns, peer.Port, hash, ct, progress);
                Catalog.NoteFile(hash, Files.Length(hash)); Catalog.MarkGameDownloaded(gameId); return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { last = ex; }
        }
        throw new IOException("The game is not reachable. Open RetroHub on the device holding it and reconnect. Partial downloads are kept for resume.", last);
        },ct);
    }

    public async Task UnpairDeviceAsync(string id)
    {
        if (Node is null) throw new IOException("Device sharing is unavailable.");
        await _syncGate.WaitAsync(_shutdown.Token);
        try { await Node.UnpairDeviceAsync(id, _shutdown.Token); }
        finally { _syncGate.Release(); LibraryChanged?.Invoke(); }
    }
}

static class Palette
{
    public static readonly Color Background = Color.FromArgb("#161616");
    public static readonly Color Text = Color.FromArgb("#D4D4D4");
    public static readonly Color Muted = Color.FromArgb("#8A8A8A");
    public static readonly Color Accent = Color.FromArgb("#FFFFFF");
    public static readonly Color Line = Color.FromArgb("#3A3A3A");
}
