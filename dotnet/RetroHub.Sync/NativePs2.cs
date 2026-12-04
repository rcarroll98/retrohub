using System.Runtime.InteropServices;

namespace RetroHub.Sync;

// Keep the PS2 core's C++ libraries isolated from PSP/Dolphin. All calls still
// run in this process and render into the MAUI play surface.
internal sealed class NativePs2
{
    internal const string RelativePath = "pcsx2/pcsx2_runtime.dll";
    internal const string PspRelativePath = "ppsspp_runtime.dll";
    private static NativePs2? _instance;
    private static NativePs2? _pspInstance;
    private readonly EmulatorEngine _engine;
    private static readonly object Gate = new();
    private readonly CreateCall _create;
    private readonly StartCall _start;
    private readonly ResizeCall _resize;
    private readonly ControlCall _pause, _resume, _stop, _destroy;
    private readonly ErrorCall _error;

    internal static NativePs2 Load()
    {
        lock (Gate)
            return _instance ??= new NativePs2(EmuLibrary.RuntimePath(RelativePath), EmulatorEngine.Pcsx2);
    }

    internal static NativePs2 LoadPsp()
    {
        lock (Gate)
            return _pspInstance ??= new NativePs2(EmuLibrary.RuntimePath(PspRelativePath), EmulatorEngine.Ppsspp);
    }

    private NativePs2(string path, EmulatorEngine engine)
    {
        _engine = engine;
        var library = NativeLibrary.Load(path);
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
        }
        catch
        {
            NativeLibrary.Free(library);
            throw;
        }
        // The module remains loaded for the lifetime of these delegates.
        EmuLibrary.RegisterLoadedRuntime(path);
    }

    internal nint Create() => _create((int)_engine);
    internal bool Start(nint handle, string game, nint surface, string? bios, string saves)
        => _start(handle, game, surface, bios, saves, 2) != 0;
    internal void Resize(nint handle, int width, int height) => _resize(handle, width, height);
    internal void Pause(nint handle) => _pause(handle);
    internal void Resume(nint handle) => _resume(handle);
    internal void Stop(nint handle) => _stop(handle);
    internal void Destroy(nint handle) => _destroy(handle);
    internal string? ReadError() => Marshal.PtrToStringUTF8(_error());

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint CreateCall(int engine);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ResizeCall(nint handle, int width, int height);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ControlCall(nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint ErrorCall();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int StartCall(nint handle,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string game, nint surface,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? bios, [MarshalAs(UnmanagedType.LPUTF8Str)] string saves, int host);
}
