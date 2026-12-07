using System.Reflection;
using System.Runtime.InteropServices;

namespace RetroHub.Sync;

public interface IEmulatorControl
{
    void Stop();
}

public sealed partial class EmulatorSession : IEmulatorControl, IStateEmulator, IDisposable
{
    private IntPtr _handle;
    private readonly EmulatorEngine _engine;
    private NativeCoreRuntime? _separateCore;

    public string? LastError { get; private set; }
    public static void ConfigureNativeDirectory(string directory) => EmuLibrary.ConfigureNativeDirectory(directory);
    public EmulatorEngine Engine => _engine;
    public string StateCoreBuild => EmuLibrary.StateCoreBuild(_engine);
    public bool CanLoadState(GameStateRecord state)
    {
        var build = StateCoreBuild;
        if (state.CoreBuild == build) return true;
        if (_engine == EmulatorEngine.Pcsx2 && OperatingSystem.IsWindows())
        {
            var ps2Runtime = EmuLibrary.RuntimePath(NativeCoreRuntime.RelativePath);
            return Ps2StateCompatibility.Allows(Path.Combine(Path.GetDirectoryName(ps2Runtime)!,
                "pcsx2-state-compatibility.json"), build, state);
        }
        if (_engine != EmulatorEngine.Ppsspp) return false;
        if (OperatingSystem.IsAndroid())
        {
            var approvals = Environment.GetEnvironmentVariable("RH_PPSSPP_STATE_COMPATIBILITY");
            return approvals is not null && PspStateCompatibility.Allows(approvals, build, state);
        }
        if (!OperatingSystem.IsWindows()) return false;
        var runtime = EmuLibrary.RuntimePath(NativeCoreRuntime.PspRelativePath);
        return PspStateCompatibility.Allows(Path.Combine(Path.GetDirectoryName(runtime)!, "ppsspp-state-compatibility.json"), build, state);
    }
    public Task SaveStateAsync(string path) => StateFileAsync(path, false);
    public bool CanAttemptState(GameStateRecord state) => CanLoadState(state)
        || PortableStateCandidates.Allows(_engine, StateCoreBuild, state);
    public Task LoadStateAsync(string path) => StateFileAsync(path, true);

    private Task StateFileAsync(string path, bool load)
    {
        if (_handle == IntPtr.Zero)
            throw new InvalidOperationException("Start a game before saving or loading a state.");
        return Task.Run(() => EmuLibrary.StateFile(_engine, path, load));
    }

    private EmulatorSession(EmulatorEngine engine) => _engine = engine;

    public static EmulatorSession Create(EmulatorEngine engine)
    {
        var session = new EmulatorSession(engine);
        try
        {
            if (OperatingSystem.IsWindows() && engine == EmulatorEngine.Pcsx2)
                session._separateCore = NativeCoreRuntime.Load();
            if (OperatingSystem.IsWindows() && engine == EmulatorEngine.Ppsspp)
                session._separateCore = NativeCoreRuntime.LoadPsp();
            if (EmulatorChoice.UsesLibretro(engine))
                session._separateCore = NativeCoreRuntime.LoadLibretro(engine);
            session._handle = session._separateCore is null ? EmuLibrary.Create((int)engine) : session._separateCore.Create();
            if (session._handle == IntPtr.Zero)
                session.LastError = (session._separateCore?.ReadError() ?? EmuLibrary.ReadError()) ?? "The emulator session could not be created.";
        }
        catch (DllNotFoundException)
        {
            session.LastError = LibraryLoadError();
        }
        catch (EntryPointNotFoundException)
        {
            session.LastError = LibraryLoadError();
        }
        return session;
    }

    public bool Start(string gamePath, IntPtr surface, string? biosDirectory, string saveDirectory)
    {
        var rejected = EmulatorLaunch.Reject(_engine, gamePath, surface, biosDirectory, saveDirectory);
        if (rejected is not null)
        {
            LastError = rejected;
            return false;
        }
        if (_handle == IntPtr.Zero)
        {
            LastError ??= LibraryLoadError();
            return false;
        }
        try
        {
            if (OperatingSystem.IsWindows() && _engine == EmulatorEngine.Dolphin)
                DolphinAudio.EnsureWindowsOutput(saveDirectory);
            var started = _separateCore is null ? EmuLibrary.Start(_handle, gamePath, surface, biosDirectory, saveDirectory, HostId())
                : _separateCore.Start(_handle, gamePath, surface, biosDirectory, saveDirectory);
            LastError = started ? null : _separateCore is null ? EmuLibrary.ReadError() : _separateCore.ReadError();
            return started;
        }
        catch (DllNotFoundException)
        {
            LastError = LibraryLoadError();
            return false;
        }
    }

    public void Resize(int width, int height, nint surface = default)
    {
        if (_handle != IntPtr.Zero)
        {
            if (_separateCore is null) EmuLibrary.Resize(_handle, width, height);
            else _separateCore.Resize(_handle, width, height, surface);
            if (OperatingSystem.IsAndroid() && _engine == EmulatorEngine.Dolphin)
                EmuLibrary.ResizeDolphinSurface(surface);
            if (OperatingSystem.IsAndroid() && _engine == EmulatorEngine.Xbox)
                EmuLibrary.ResizeXboxSurface(surface);
        }
    }

    public static void SetPspHostActive(bool active) => EmuLibrary.SetPspHostActive(active);

    public static void PresentLibretroPad(EmulatorEngine engine, XboxPadSource source) => NativeCoreRuntime.PresentLibretroPad(engine, source);

    public bool SwitchWiiUGamePadScreen() => _handle != 0 && _separateCore?.SwitchGamePadScreen(_handle) == true;

    public void PresentWiiUGamePadTouch(short x, short y, bool pressed)
    {
        if (_handle != 0) _separateCore?.GamePadTouch(_handle, x, y, pressed);
    }

    public static IntPtr PlaceHostView(IntPtr surface)
    {
        if (surface == IntPtr.Zero || !EmuLibrary.IsLoaded)
            return IntPtr.Zero;
        try
        {
            return EmuLibrary.PlaceHostView(surface);
        }
        catch (EntryPointNotFoundException)
        {
            return IntPtr.Zero;
        }
        catch (DllNotFoundException)
        {
            return IntPtr.Zero;
        }
    }

    public void Pause()
    {
        if (_handle != IntPtr.Zero)
        {
            if (_separateCore is null) EmuLibrary.Pause(_handle);
            else _separateCore.Pause(_handle);
        }
    }

    public void Resume()
    {
        if (_handle != IntPtr.Zero)
        {
            if (_separateCore is null) EmuLibrary.Resume(_handle);
            else _separateCore.Resume(_handle);
        }
    }

    public void Stop()
    {
        if (_handle != IntPtr.Zero)
        {
            if (_separateCore is null) EmuLibrary.Stop(_handle);
            else _separateCore.Stop(_handle);
        }
    }

    public void Dispose()
    {
        var handle = Interlocked.Exchange(ref _handle, IntPtr.Zero);
        if (handle != IntPtr.Zero)
        {
            if (_separateCore is null) EmuLibrary.Destroy(handle);
            else _separateCore.Destroy(handle);
        }
    }

    internal static string LibraryLoadError()
    {
        if (OperatingSystem.IsAndroid())
            return "The emulator library is not loaded.";
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsMacCatalyst())
            return "The emulator library is not loaded. On this Mac, the picture is drawn by the native arm64 library.";
        return "The emulator library is not loaded.";
    }

    private static int HostId()
    {
        if (OperatingSystem.IsAndroid())
            return 1;
        if (OperatingSystem.IsWindows())
            return 2;
        return 3;
    }
}

internal static partial class EmuLibrary
{
    private const string Name = "retrohub_emu";

    public static bool IsLoaded { get; private set; }

    private static string? _libraryDirectory;
    internal static void RegisterLoadedRuntime(string path)
    {
        // The PS2 runtime is nested; preserve the app's root for other cores.
        if (Path.GetFileName(path) == NativeCoreRuntime.PspRelativePath)
            _libraryDirectory = Path.GetDirectoryName(path);
        IsLoaded = true;
    }
    internal static void ConfigureNativeDirectory(string directory)
    {
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException(directory);
        _libraryDirectory = Path.GetFullPath(directory);
    }
    private static DolphinPadSet? _dolphinPad;
    private static DolphinResize? _dolphinResize;
    private static DolphinResize? _xboxResize;
    internal static void ResizeXboxSurface(nint surface)
    {
        if (!IsLoaded || _libraryDirectory is null) return;
        if (_xboxResize is null)
        {
            var module = NativeLibrary.Load(Path.Combine(_libraryDirectory, "libhakux_runtime.so"));
            _xboxResize = Marshal.GetDelegateForFunctionPointer<DolphinResize>(NativeLibrary.GetExport(module, "rh_hakux_surface"));
        }
        _xboxResize(surface);
    }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void DolphinResize(nint surface);

    internal static void ResizeDolphinSurface(nint surface)
    {
        if (!IsLoaded || _libraryDirectory is null) return;
        lock (DolphinPadGate)
        {
            if (_dolphinResize is null)
            {
                var module = NativeLibrary.Load(Path.Combine(_libraryDirectory, "libdolphin_runtime.so"));
                _dolphinResize = Marshal.GetDelegateForFunctionPointer<DolphinResize>(NativeLibrary.GetExport(module, "rh_dolphin_resize"));
            }
            _dolphinResize(surface);
        }
    }
    private static Ps2PadSet? _ps2Pad;
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Ps2PadSet([In] float[] values, int count);
    internal static void PresentPs2Pad(float[] values)
    {
        if (!OperatingSystem.IsWindows() && (!OperatingSystem.IsAndroid() || !IsLoaded || _libraryDirectory is null)) return;
        if (_ps2Pad is null)
        {
            var module = NativeLibrary.Load(OperatingSystem.IsWindows()
                ? RuntimePath(NativeCoreRuntime.RelativePath) : Path.Combine(_libraryDirectory!, "libretrohub_emu.so"));
            _ps2Pad = Marshal.GetDelegateForFunctionPointer<Ps2PadSet>(NativeLibrary.GetExport(module, "rh_ps2_pad_set"));
        }
        _ps2Pad(values, values.Length);
    }
    private static int _dolphinPadProbe;
    private static readonly object DolphinPadGate = new();
    private static readonly Dictionary<EmulatorEngine, (StateFileCall Call, string Build)> StateCalls = new();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int StateFileCall(IntPtr path, int load, IntPtr error, int errorCapacity);

    private static (StateFileCall Call, string Build) BindState(EmulatorEngine engine)
    {
        lock (StateCalls)
        {
            if (StateCalls.TryGetValue(engine, out var bound))
                return bound;
            if (engine == EmulatorEngine.Xbox)
                throw new NotSupportedException("Xbox snapshots require the virtual hard drive too. Portable Xbox states are not available yet.");
            var ps2 = OperatingSystem.IsWindows() && engine == EmulatorEngine.Pcsx2;
            var windowsPsp = OperatingSystem.IsWindows() && engine == EmulatorEngine.Ppsspp;
            if (!ps2 && !windowsPsp && string.IsNullOrEmpty(_libraryDirectory))
                throw new NotSupportedException("Save states are unavailable in this emulator build.");
            var dolphin = engine == EmulatorEngine.Dolphin;
            var name = dolphin ? (OperatingSystem.IsWindows() ? "dolphin_runtime.dll"
                : OperatingSystem.IsAndroid() ? "libdolphin_runtime.so" : "libdolphin_runtime.dylib")
                : engine == EmulatorEngine.Ppsspp && OperatingSystem.IsAndroid() ? "libppsspp_runtime.so" : LibraryNames()[0];
            var path = ps2 ? RuntimePath(NativeCoreRuntime.RelativePath) : windowsPsp ? RuntimePath(NativeCoreRuntime.PspRelativePath) : Path.Combine(_libraryDirectory!, name);
            var symbol = dolphin ? "rh_dolphin_state" : engine == EmulatorEngine.Ppsspp ? "rh_ppsspp_state" : "rh_ps2_state";
            var handle = NativeLibrary.Load(path);
            if (!NativeLibrary.TryGetExport(handle, symbol, out var address))
            {
                NativeLibrary.Free(handle);
                throw new NotSupportedException("Save states are unavailable in this emulator build.");
            }
            using var input = File.OpenRead(path);
            var build = Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();
            bound = (Marshal.GetDelegateForFunctionPointer<StateFileCall>(address), build);
            StateCalls.Add(engine, bound);
            return bound;
        }
    }

    internal static string StateCoreBuild(EmulatorEngine engine) => BindState(engine).Build;

    internal static string RuntimePath(string name)
        => SearchDirectories().Select(directory => Path.Combine(directory, name)).FirstOrDefault(File.Exists)
            ?? throw new DllNotFoundException($"The emulator runtime ({name}) is missing from this build.");

    internal static void StateFile(EmulatorEngine engine, string path, bool load)
    {
        var bound = BindState(engine);
        using var file = new Utf8Buffer(path);
        var error = Marshal.AllocHGlobal(2048);
        try
        {
            Marshal.WriteByte(error, 0);
            if (bound.Call(file.Pointer, load ? 1 : 0, error, 2048) == 0)
                throw new IOException(Marshal.PtrToStringUTF8(error) is { Length: > 0 } text ? text : "The emulator could not complete the state operation.");
        }
        finally { Marshal.FreeHGlobal(error); }
    }

    static EmuLibrary()
    {
        NativeLibrary.SetDllImportResolver(typeof(EmuLibrary).Assembly, Resolve);
    }

    public static IntPtr Create(int engine)
    {
        var handle = rh_emu_create(engine);
        // Android may resolve packaged P/Invokes without calling our resolver.
        // A successful native call also establishes that pad APIs can be used.
        if (handle != IntPtr.Zero) IsLoaded = true;
        return handle;
    }

    public static bool Start(IntPtr emu, string gamePath, IntPtr surface, string? biosDirectory, string saveDirectory, int host)
    {
        using var game = new Utf8Buffer(gamePath);
        using var bios = new Utf8Buffer(string.IsNullOrEmpty(biosDirectory) ? null : biosDirectory);
        using var save = new Utf8Buffer(saveDirectory);
        return rh_emu_start(emu, game.Pointer, surface, bios.Pointer, save.Pointer, host) != 0;
    }

    public static void Resize(IntPtr emu, int width, int height) => rh_emu_resize(emu, width, height);

    public static IntPtr PlaceHostView(IntPtr surface) => rh_ps2_macos_view(surface);
    public static void Pause(IntPtr emu) => rh_emu_pause(emu);
    public static void Resume(IntPtr emu) => rh_emu_resume(emu);
    public static void Stop(IntPtr emu) => rh_emu_stop(emu);
    public static void Destroy(IntPtr emu) => rh_emu_destroy(emu);

    public static string? ReadError()
    {
        var pointer = rh_emu_last_error();
        var text = pointer == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(pointer);
        return string.IsNullOrEmpty(text) ? null : text;
    }

    private static IntPtr Resolve(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!string.Equals(libraryName, Name, StringComparison.Ordinal))
            return IntPtr.Zero;
        if (OperatingSystem.IsAndroid() && _libraryDirectory is not null)
        {
            var handle = NativeLibrary.Load(Path.Combine(_libraryDirectory, "libretrohub_emu.so"));
            IsLoaded = handle != IntPtr.Zero;
            return handle;
        }
        if (OperatingSystem.IsAndroid()) return IntPtr.Zero;
        foreach (var candidate in Candidates())
        {
            if (!File.Exists(candidate))
                continue;
            try
            {
                var handle = NativeLibrary.Load(candidate);
                IsLoaded = handle != IntPtr.Zero;
                if (IsLoaded)
                    _libraryDirectory = Path.GetDirectoryName(candidate);
                return handle;
            }
            catch (DllNotFoundException)
            {
            }
            catch (BadImageFormatException)
            {
            }
        }
        return IntPtr.Zero;
    }

    private static string[] LibraryNames()
    {
        if (OperatingSystem.IsWindows())
            return new[] { "retrohub_emu.dll" };
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsMacCatalyst())
            return new[] { "libretrohub_emu.dylib" };
        return new[] { "libretrohub_emu.so" };
    }

    private static IEnumerable<string> Candidates()
    {
        var names = LibraryNames();
        foreach (var directory in SearchDirectories())
        {
            foreach (var name in names)
                yield return Path.Combine(directory, name);
        }
    }

    private static IEnumerable<string> SearchDirectories()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var start in new[]
        {
            _libraryDirectory,
            AppContext.BaseDirectory,
            Path.GetDirectoryName(typeof(EmuLibrary).Assembly.Location),
            Path.GetDirectoryName(Assembly.GetEntryAssembly()?.Location),
            Path.GetDirectoryName(Environment.ProcessPath),
            Environment.CurrentDirectory
        })
        {
            if (string.IsNullOrEmpty(start))
                continue;
            var dir = new DirectoryInfo(start);
            while (dir is not null)
            {
                if (seen.Add(dir.FullName))
                    yield return dir.FullName;
                if (dir.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var relative in new[] { "Contents/MonoBundle", "Contents/MacOS", "Contents/Frameworks" })
                    {
                        var bundled = Path.Combine(dir.FullName, relative);
                        if (seen.Add(bundled))
                            yield return bundled;
                    }
                    // The sandbox can read this bundle and cannot see native/build outside it.
                    break;
                }
                foreach (var relative in new[]
                {
                    Path.Combine("native", "build"),
                    Path.Combine("native", "build", "macos"),
                    Path.Combine("native", "build", "android-arm64"),
                    Path.Combine("native", "build", "windows-x64"),
                    Path.Combine("native", "build", "windows-arm64")
                })
                {
                    var nested = Path.Combine(dir.FullName, relative);
                    if (seen.Add(nested))
                        yield return nested;
                }
                dir = dir.Parent;
            }
        }
    }

    [DllImport(Name, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr rh_emu_create(int engine);

    [DllImport(Name, CallingConvention = CallingConvention.Cdecl)]
    private static extern int rh_emu_start(IntPtr emu, IntPtr gamePath, IntPtr surface, IntPtr biosDir, IntPtr saveDir, int host);

    [DllImport(Name, CallingConvention = CallingConvention.Cdecl)]
    private static extern void rh_emu_resize(IntPtr emu, int width, int height);

    [DllImport(Name, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr rh_ps2_macos_view(IntPtr surface);

    [DllImport(Name, CallingConvention = CallingConvention.Cdecl)]
    private static extern void rh_emu_pause(IntPtr emu);

    [DllImport(Name, CallingConvention = CallingConvention.Cdecl)]
    private static extern void rh_emu_resume(IntPtr emu);

    [DllImport(Name, CallingConvention = CallingConvention.Cdecl)]
    private static extern void rh_emu_stop(IntPtr emu);

    [DllImport(Name, CallingConvention = CallingConvention.Cdecl)]
    private static extern void rh_emu_destroy(IntPtr emu);

    [DllImport(Name, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr rh_emu_last_error();

    [DllImport(Name, EntryPoint = "rh_xbox_pad_set", CallingConvention = CallingConvention.Cdecl)]
    internal static extern void PresentXboxPad(ushort buttons, short leftX, short leftY, short rightX, short rightY, short leftTrigger, short rightTrigger);

    private static PspPadSet? _pspPad;
    private static PspHostActive? _pspHostActive;
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void PspHostActive(int active);

    public static void SetPspHostActive(bool active)
    {
        if (!OperatingSystem.IsAndroid() || _libraryDirectory is null) return;
        if (_pspHostActive is null)
        {
            var module = NativeLibrary.Load(Path.Combine(_libraryDirectory, "libppsspp_runtime.so"));
            _pspHostActive = Marshal.GetDelegateForFunctionPointer<PspHostActive>(NativeLibrary.GetExport(module, "rh_ppsspp_host_active"));
        }
        _pspHostActive(active ? 1 : 0);
    }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void PspPadSet(uint buttons, float leftX, float leftY, float rightX, float rightY);

    internal static void PresentPspPad(uint buttons, float leftX, float leftY, float rightX, float rightY)
    {
        if (OperatingSystem.IsAndroid() || OperatingSystem.IsWindows())
        {
            if (!OperatingSystem.IsWindows()&&_libraryDirectory is null) return;
            if (_pspPad is null)
            {
                var path=OperatingSystem.IsWindows()?RuntimePath(NativeCoreRuntime.PspRelativePath)
                    :Path.Combine(_libraryDirectory!,"libppsspp_runtime.so");
                var module = NativeLibrary.Load(path);
                _pspPad = Marshal.GetDelegateForFunctionPointer<PspPadSet>(NativeLibrary.GetExport(module, "rh_ppsspp_pad_set"));
            }
            _pspPad(buttons, leftX, leftY, rightX, rightY);
            return;
        }
        PresentPspPadImported(buttons, leftX, leftY, rightX, rightY);
    }

    [DllImport(Name, EntryPoint = "rh_ppsspp_pad_set", CallingConvention = CallingConvention.Cdecl)]
    private static extern void PresentPspPadImported(uint buttons, float leftX, float leftY, float rightX, float rightY);

    // Dolphin's pad lives in libdolphin_runtime, which this process already
    // loaded beside libretrohub_emu. Loading that same file returns the image
    // SI polls, so the sample is not written into a second copy.
    internal static void PresentGameCubePad(int connected, ushort buttons, byte stickX, byte stickY, byte substickX, byte substickY, byte triggerLeft, byte triggerRight)
    {
        if (!IsLoaded || !(OperatingSystem.IsMacOS() || OperatingSystem.IsMacCatalyst() || OperatingSystem.IsWindows() || OperatingSystem.IsAndroid()))
            return;
        lock (DolphinPadGate)
        {
            if (_dolphinPadProbe == 0)
                BindDolphinPad();
            _dolphinPad?.Invoke(connected, buttons, stickX, stickY, substickX, substickY, triggerLeft, triggerRight);
        }
    }

    private static void BindDolphinPad()
    {
        _dolphinPadProbe = 2;
        if (string.IsNullOrEmpty(_libraryDirectory))
            return;
        var file = OperatingSystem.IsWindows() ? "dolphin_runtime.dll" : OperatingSystem.IsAndroid() ? "libdolphin_runtime.so" : "libdolphin_runtime.dylib";
        var path = Path.Combine(_libraryDirectory, file);
        if (!File.Exists(path))
            return;
        try
        {
            var handle = NativeLibrary.Load(path);
            var symbol = NativeLibrary.GetExport(handle, "rh_dolphin_pad_set");
            _dolphinPad = Marshal.GetDelegateForFunctionPointer<DolphinPadSet>(symbol);
            _dolphinPadProbe = 1;
        }
        catch (EntryPointNotFoundException)
        {
        }
        catch (DllNotFoundException)
        {
        }
        catch (BadImageFormatException)
        {
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void DolphinPadSet(int connected, ushort buttons, byte stickX, byte stickY, byte substickX, byte substickY, byte triggerLeft, byte triggerRight);

    private readonly struct Utf8Buffer : IDisposable
    {
        public IntPtr Pointer { get; }
        public Utf8Buffer(string? value) => Pointer = value is null ? IntPtr.Zero : Marshal.StringToCoTaskMemUTF8(value);
        public void Dispose()
        {
            if (Pointer != IntPtr.Zero)
                Marshal.FreeCoTaskMem(Pointer);
        }
    }
}
