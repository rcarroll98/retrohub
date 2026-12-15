using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using RetroHub.Sync;

namespace RetroHub.App;

// Xenia's native window loop and final shutdown are process-wide. The worker
// owns that lifetime while the renderer stays in the RetroHub play surface.
sealed class Xbox360Player : IDisposable
{
    private const uint ControlMessage = 0x8000 + 0x360;
    private const uint CloseMessage = 0x0010;
    private readonly Process _worker;
    private readonly nint _parent;
    private readonly string _exchange;
    private readonly string _storage;
    private readonly FileStream _storageLock;
    private nint _window;
    private Task<string?>? _preparing;
    internal Xbox360GameSave? Saves { get; private set; }

    private Xbox360Player(Process worker, nint parent, string storage, string exchange, FileStream storageLock)
    {
        _worker = worker;
        _parent = parent;
        _storage = storage;
        _exchange = exchange;
        _storageLock = storageLock;
    }

    internal Task WaitForExitAsync() => _worker.WaitForExitAsync();
    internal int ExitCode => _worker.ExitCode;

    internal static Xbox360Player Start(string game, nint parent)
    {
        if (parent == 0) throw new InvalidOperationException("The Xbox 360 display is still preparing.");
        string executable = Path.Combine(AppContext.BaseDirectory, "xbox360", "xenia_canary.exe");
        if (!File.Exists(executable))
            throw new InvalidOperationException("Xenia Canary is unavailable in this RetroHub build.");
        string storage = Path.Combine(FileSystem.Current.AppDataDirectory, "xbox360");
        Directory.CreateDirectory(storage);
        var storageLock = new FileStream(Path.Combine(storage, "session.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        string exchange = Path.Combine(storage, "launch-" + Guid.NewGuid().ToString("N"));
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = storage };
        start.ArgumentList.Add("--storage_root=" + storage);
        start.ArgumentList.Add("--log_file=" + Path.Combine(storage, "xenia.log"));
        start.ArgumentList.Add("--retrohub_parent_hwnd=" + ((nuint)parent).ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add("--retrohub_save_exchange=" + exchange);
        start.ArgumentList.Add("--fullscreen=false");
        start.ArgumentList.Add("--discord=false");
        start.ArgumentList.Add("--hid=any");
        start.ArgumentList.Add("--keyboard_mode=1");
        start.ArgumentList.Add("--retrohub_profile_database=" +
            Path.Combine(AppContext.BaseDirectory, "xbox360", "profiles", "game-settings.toml"));
        if (XboxDisc.ReadXbox360TitleId(game) is uint titleId)
            start.ArgumentList.Add("--retrohub_startup_title=" + titleId.ToString("X8", CultureInfo.InvariantCulture));
        start.ArgumentList.Add(game);
        try
        {
            Directory.CreateDirectory(exchange);
            var worker = Process.Start(start) ?? throw new IOException("Xenia Canary could not be started.");
            return new Xbox360Player(worker, parent, storage, exchange, storageLock);
        }
        catch
        {
            storageLock.Dispose();
            throw;
        }
    }

    internal Task<string?> PrepareSavesAsync(Catalog catalog, FileStore files, string gameId)
        => _preparing ??= PrepareSavesCoreAsync(catalog, files, gameId);

    private async Task<string?> PrepareSavesCoreAsync(Catalog catalog, FileStore files, string gameId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        try
        {
            while (!_worker.HasExited && !File.Exists(Path.Combine(_exchange, "ready")))
                await Task.Delay(50, timeout.Token);
            if (_worker.HasExited) throw new IOException("Xenia closed before preparing its saved games.");
            var identity = await File.ReadAllLinesAsync(Path.Combine(_exchange, "identity"), timeout.Token);
            if (identity.Length != 3 || !Path.IsPathFullyQualified(identity[2]))
                throw new InvalidDataException("Xenia returned invalid save storage information.");
            Saves = new Xbox360GameSave(_storage, identity[0], identity[1], files, catalog, gameId, identity[2]);
            bool restored = await Task.Run(Saves.Prepare);
            return restored ? "Latest in-game save restored. Choose Continue or Load in the game." : null;
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            throw new IOException("Xenia did not report its title and save profile.");
        }
        catch (IOException ex) when (File.Exists(Path.Combine(_exchange, "ready")))
        {
            return "Existing in-game progress kept. " + ex.Message;
        }
        finally { AllowLaunch(); }
    }

    private void AllowLaunch()
    {
        if (Directory.Exists(_exchange)) File.WriteAllText(Path.Combine(_exchange, "continue"), "");
    }

    internal async Task WaitForWindowAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        try
        {
            while (_window == 0 && !_worker.HasExited)
            {
                var candidate = FindWindowExW(_parent, 0, "XeniaWindowClass", null);
                if (candidate != 0 && GetWindowThreadProcessId(candidate, out int owner) != 0 && owner == _worker.Id)
                {
                    _window = candidate;
                    Resize();
                    return;
                }
                await Task.Delay(50, timeout.Token);
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            throw new IOException("Xenia Canary did not create its game display.");
        }
        throw new IOException("Xenia Canary closed before opening the game display.");
    }

    internal void Resize() => Send(0);
    internal void Pause() => Send(1);
    internal void Resume() => Send(2);

    private void Send(nuint command)
    {
        if (OwnsWindow()) PostMessageW(_window, ControlMessage, command, 0);
    }

    private bool OwnsWindow() => _window != 0 &&
        GetWindowThreadProcessId(_window, out int owner) != 0 && owner == _worker.Id;

    internal async Task StopAsync()
    {
        if (_worker.HasExited) return;
        if (_preparing is { } preparing)
        {
            try { await preparing; }
            catch (IOException) { }
        }
        if (_worker.HasExited) return;
        AllowLaunch();
        if (_window == 0)
        {
            try { _worker.Kill(); }
            catch (InvalidOperationException) when (_worker.HasExited) { }
            await _worker.WaitForExitAsync();
            return;
        }
        if (OwnsWindow()) PostMessageW(_window, CloseMessage, 0, 0);
        await _worker.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
    }

    public void Dispose()
    {
        _worker.Dispose();
        _storageLock.Dispose();
        foreach (string name in new[] { "identity", "ready", "continue" })
            File.Delete(Path.Combine(_exchange, name));
        if (Directory.Exists(_exchange)) Directory.Delete(_exchange);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint FindWindowExW(nint parent, nint after, string? className, string? name);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint window, out int processId);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint window, uint message, nuint wParam, nint lParam);
}
