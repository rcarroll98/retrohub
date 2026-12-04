using Android.App;
using Android.Runtime;

namespace RetroHub.App;

[Application]
public class MainApplication : MauiApplication
{
    public MainApplication(IntPtr handle, JniHandleOwnership ownership)
        : base(handle, ownership)
    {
    }

    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

    public override void OnCreate()
    {
        var nativeDirectory = ApplicationInfo?.NativeLibraryDir;
        if (!string.IsNullOrWhiteSpace(nativeDirectory))
            RetroHub.Sync.EmulatorSession.ConfigureNativeDirectory(nativeDirectory);
        base.OnCreate();
    }
}
