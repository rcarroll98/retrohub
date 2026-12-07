using System.Runtime.InteropServices;

namespace RetroHub.Sync;

// Keep the PS2 core's C++ libraries isolated from PSP/Dolphin. All calls still
// run in this process and render into the MAUI play surface.
internal sealed class NativeCoreRuntime
{
    internal const string RelativePath = "pcsx2/pcsx2_runtime.dll";
    internal const string PspRelativePath = "ppsspp_runtime.dll";
    private static NativeCoreRuntime? _instance;
    private static NativeCoreRuntime? _pspInstance;
    private static readonly Lazy<NativeCoreRuntime?> SwanStation = new(() => TryLoadLibretro(EmulatorEngine.SwanStation, "swanstation"));
    private static readonly Lazy<NativeCoreRuntime?> Flycast = new(() => TryLoadLibretro(EmulatorEngine.Flycast, "flycast"));
    private static readonly Lazy<NativeCoreRuntime?> Cemu = new(() => TryLoadLibretro(EmulatorEngine.Cemu, "cemu"));
    private readonly EmulatorEngine _engine;
    private static readonly object Gate = new();
    private readonly CreateCall _create;
    private readonly StartCall _start;
    private readonly ResizeCall _resize;
    private readonly ControlCall _pause, _resume, _stop, _destroy;
    private readonly ErrorCall _error;
    private readonly PadCall? _pad;
    private readonly SurfaceCall? _surface;
    private readonly ControlCall? _switchGamePadScreen;
    private readonly TouchCall? _gamePadTouch;

    internal static NativeCoreRuntime Load()
    {
        lock (Gate)
            return _instance ??= new NativeCoreRuntime(EmuLibrary.RuntimePath(RelativePath), EmulatorEngine.Pcsx2);
    }

    internal static NativeCoreRuntime LoadPsp()
    {
        lock (Gate)
            return _pspInstance ??= new NativeCoreRuntime(EmuLibrary.RuntimePath(PspRelativePath), EmulatorEngine.Ppsspp);
    }

    private static NativeCoreRuntime? Libretro(EmulatorEngine engine) => engine switch
    {
        EmulatorEngine.SwanStation => SwanStation.Value,
        EmulatorEngine.Flycast => Flycast.Value,
        EmulatorEngine.Cemu => Cemu.Value,
        _ => null
    };

    internal static bool HasLibretro(EmulatorEngine engine) => Libretro(engine) is not null;
    internal static NativeCoreRuntime LoadLibretro(EmulatorEngine engine) => Libretro(engine)
        ?? throw new DllNotFoundException($"{EmulatorChoice.DisplayName(engine)} is unavailable in this build.");

    private static NativeCoreRuntime? TryLoadLibretro(EmulatorEngine engine, string coreName)
    {
        try
        {
            if (OperatingSystem.IsAndroid() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
            {
                if (!NativeLibrary.TryLoad($"lib{coreName}_libretro.so", typeof(NativeCoreRuntime).Assembly, null, out var core))
                    return null;
                // Android runs Cemu's C++ static destructors on dlclose, even
                // after an availability probe. Keep one process-lifetime
                // reference so Cemu can stop and boot again in this app.
                if (engine != EmulatorEngine.Cemu)
                    NativeLibrary.Free(core);
                return new("libretrohub_libretro.so", engine);
            }
            if (OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64)
            {
                EmuLibrary.RuntimePath($"libretro/{coreName}_libretro.dll");
                return new(EmuLibrary.RuntimePath("libretro/retrohub_libretro.dll"), engine);
            }
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
        catch (BadImageFormatException) { }
        return null;
    }

    private NativeCoreRuntime(string path, EmulatorEngine engine)
    {
        _engine = engine;
        var library = NativeLibrary.Load(path, typeof(NativeCoreRuntime).Assembly, null);
        try
        {
            T Bind<T>(string name) where T : Delegate
                => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));
            _create = Bind<CreateCall>("rh_emu_create");
            _start = Bind<StartCall>("rh_emu_start");
            _resize = Bind<ResizeCall>("rh_emu_resize");
            _pause = Bind<ControlCall>("rh_emu_pause");
            _resume = Bind<ControlCall>("rh_emu_resume");
            _stop = Bind<ControlCall>("rh_emu_stop");
            _destroy = Bind<ControlCall>("rh_emu_destroy");
            _error = Bind<ErrorCall>("rh_emu_last_error");
            if (EmulatorChoice.UsesLibretro(engine))
            {
                if (engine != EmulatorEngine.SwanStation && Bind<SupportsCall>("rh_libretro_supports")((int)engine) == 0)
                    throw new DllNotFoundException("The Vulkan libretro play surface is unavailable.");
                _pad = Bind<PadCall>("rh_libretro_pad");
                _surface = Bind<SurfaceCall>("rh_libretro_surface");
                if (engine == EmulatorEngine.Cemu && NativeLibrary.TryGetExport(library, "rh_libretro_switch_gamepad_screen", out var screen))
                {
                    _switchGamePadScreen = Marshal.GetDelegateForFunctionPointer<ControlCall>(screen);
                    _gamePadTouch = Bind<TouchCall>("rh_libretro_gamepad_touch");
                }
            }
        }
        catch
        {
            NativeLibrary.Free(library);
            throw;
        }
        // The module remains loaded for the lifetime of these delegates.
        if (!EmulatorChoice.UsesLibretro(engine))
            EmuLibrary.RegisterLoadedRuntime(path);
    }

    internal nint Create() => _create((int)_engine);
    internal bool Start(nint handle, string game, nint surface, string? bios, string saves)
        => _start(handle, game, surface, bios, saves, OperatingSystem.IsAndroid() ? 1 : 2) != 0;
    internal void Resize(nint handle, int width, int height, nint surface)
    {
        _resize(handle, width, height);
        _surface?.Invoke(handle, surface);
    }

    internal static void PresentLibretroPad(EmulatorEngine engine, XboxPadSource source)
    {
        static uint Bit(bool pressed, int index) => pressed ? 1u << index : 0u;
        static short Axis(float value) => (short)(Math.Clamp(value, -1, 1) * short.MaxValue);
        uint mask = Bit(source.South, 0) | Bit(source.West, 1) | Bit(source.Back, 2) | Bit(source.Start, 3)
            | Bit(source.Up, 4) | Bit(source.Down, 5) | Bit(source.Left, 6) | Bit(source.Right, 7)
            | Bit(source.East, 8) | Bit(source.North, 9) | Bit(source.LeftShoulder, 10) | Bit(source.RightShoulder, 11)
            | Bit(source.LeftTrigger > .5f, 12) | Bit(source.RightTrigger > .5f, 13)
            | Bit(source.LeftStick, 14) | Bit(source.RightStick, 15);
        Libretro(engine)?._pad?.Invoke(mask, Axis(source.LeftX), Axis(-source.LeftY), Axis(source.RightX), Axis(-source.RightY));
    }
    internal void Pause(nint handle) => _pause(handle);
    internal bool SwitchGamePadScreen(nint handle)
    {
        if (_switchGamePadScreen is null) return false;
        _switchGamePadScreen(handle);
        return true;
    }

    internal void GamePadTouch(nint handle, short x, short y, bool pressed)
        => _gamePadTouch?.Invoke(handle, x, y, pressed ? 1 : 0);
    internal void Resume(nint handle) => _resume(handle);
    internal void Stop(nint handle) => _stop(handle);
    internal void Destroy(nint handle) => _destroy(handle);
    internal string? ReadError() => Marshal.PtrToStringUTF8(_error());

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint CreateCall(int engine);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ResizeCall(nint handle, int width, int height);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ControlCall(nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint ErrorCall();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int SupportsCall(int engine);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void PadCall(uint mask, short lx, short ly, short rx, short ry);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void TouchCall(nint handle, short x, short y, int pressed);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SurfaceCall(nint handle, nint surface);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int StartCall(nint handle,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string game, nint surface,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? bios, [MarshalAs(UnmanagedType.LPUTF8Str)] string saves, int host);
}
