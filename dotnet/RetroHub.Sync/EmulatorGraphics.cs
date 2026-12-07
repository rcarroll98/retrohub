using System.Runtime.InteropServices;

namespace RetroHub.Sync;

public sealed partial class EmulatorSession
{
    public int InternalResolution(int value=-1)
    {
        if(value!=-1&&value is <1 or >4) throw new ArgumentOutOfRangeException(nameof(value));
        if(_handle==IntPtr.Zero) throw new InvalidOperationException("Start a game before changing graphics.");
        return EmuLibrary.Resolution(_engine,value);
    }
}
internal static partial class EmuLibrary
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int ResolutionCall(int value);
    static readonly Dictionary<EmulatorEngine,ResolutionCall> ResolutionCalls=new();
    internal static int Resolution(EmulatorEngine engine,int value)
    {
        ResolutionCall call;
        lock(ResolutionCalls)
        {
            if(!ResolutionCalls.TryGetValue(engine,out call!))
            {
                if(engine==EmulatorEngine.Xbox) throw new NotSupportedException("This Xbox integration does not expose graphics controls yet.");
                bool ps2=engine is EmulatorEngine.Pcsx2 or EmulatorEngine.ArmsX2;
                string path=OperatingSystem.IsWindows()&&ps2?RuntimePath(NativeCoreRuntime.RelativePath)
                    :OperatingSystem.IsWindows()&&engine==EmulatorEngine.Ppsspp?RuntimePath(NativeCoreRuntime.PspRelativePath)
                    :Path.Combine(_libraryDirectory??throw new NotSupportedException("Graphics controls are unavailable in this build."),engine==EmulatorEngine.Dolphin
                        ?OperatingSystem.IsWindows()?"dolphin_runtime.dll":OperatingSystem.IsAndroid()?"libdolphin_runtime.so":"libdolphin_runtime.dylib"
                        :OperatingSystem.IsAndroid()&&engine==EmulatorEngine.Ppsspp?"libppsspp_runtime.so":LibraryNames()[0]);
                var handle=NativeLibrary.Load(path);
                string symbol=engine==EmulatorEngine.Dolphin?"rh_dolphin_resolution":ps2?"rh_ps2_resolution":"rh_ppsspp_resolution";
                if(!NativeLibrary.TryGetExport(handle,symbol,out var address))
                {
                    NativeLibrary.Free(handle); throw new NotSupportedException("This emulator build needs an update to expose graphics controls.");
                }
                ResolutionCalls[engine]=call=Marshal.GetDelegateForFunctionPointer<ResolutionCall>(address);
            }
        }
        int result=call(value);
        if(result<=0) throw new IOException("The emulator could not change graphics. Ensure the game is running.");
        return result;
    }
}
