using System.Runtime.InteropServices;
namespace RetroHub.App;

static class AndroidNativeResources
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static bool _ready;
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SetJavaEnvironment(nint environment);
    [DllImport("libc", EntryPoint = "setenv", SetLastError = true)]
    private static extern int SetNativeEnvironment([MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string value, int overwrite);

    private static void SetEnvironment(string name, string value)
    {
        Environment.SetEnvironmentVariable(name, value);
        // Native emulator libraries use libc getenv, not the managed environment.
        if (SetNativeEnvironment(name, value, 1) != 0)
            throw new IOException($"Could not configure emulator resource path: {name}.");
    }

    public static async Task EnsureAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (_ready) return;
            var root = Path.Combine(FileSystem.Current.AppDataDirectory, "native-resources");
            var assets = Android.App.Application.Context.Assets
                ?? throw new IOException("Android assets are unavailable.");
            async Task Copy(string relative)
            {
                var children = assets.List(relative) ?? [];
                if (children.Length > 0)
                {
                    foreach (var child in children) await Copy(relative + "/" + child);
                    return;
                }
                var destination = Path.Combine(FileSystem.Current.AppDataDirectory, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                using var input = assets.Open(relative);
                await using var output = File.Create(destination);
                await input.CopyToAsync(output);
            }
            var clock=System.Diagnostics.Stopwatch.StartNew();
            var context=Android.App.Application.Context;
            var package=context.PackageManager!.GetPackageInfo(context.PackageName!, (Android.Content.PM.PackageInfoFlags)0)!;
            string version=$"{package.LongVersionCode}:{package.LastUpdateTime}";
            bool reused=await Task.Run(async()=>
            {
                string marker=Path.Combine(root,".installed-version");
                if(File.Exists(marker)&&File.ReadAllText(marker)==version&&
                    new[]{"ps2","dolphin","ppsspp"}.All(name=>Directory.Exists(Path.Combine(root,name))))return true;
                await Copy("native-resources");
                string pending=marker+".tmp";
                await File.WriteAllTextAsync(pending,version);File.Move(pending,marker,true);
                return false;
            });
            Android.Util.Log.Info("RetroHubStartup",$"Native resources {(reused?"reused":"installed")} in {clock.ElapsedMilliseconds} ms");
            SetEnvironment("RH_ARMSX2_RESOURCES", Path.Combine(root, "ps2"));
            SetEnvironment("RH_DOLPHIN_RESOURCES", Path.Combine(root, "dolphin") + "/");
            SetEnvironment("RH_PPSSPP_RESOURCES", Path.Combine(root, "ppsspp"));
            SetEnvironment("RH_PPSSPP_CACHE", Path.Combine(FileSystem.Current.CacheDirectory, "ppsspp"));
            SetEnvironment("RH_PPSSPP_STATE_COMPATIBILITY", Path.Combine(root, "ppsspp", "state-compatibility.json"));
            var nativeDirectory = Android.App.Application.Context.ApplicationInfo?.NativeLibraryDir
                ?? throw new IOException("Android native library directory is unavailable.");
            var module = NativeLibrary.Load(Path.Combine(nativeDirectory, "libppsspp_runtime.so"));
            var setEnvironment = Marshal.GetDelegateForFunctionPointer<SetJavaEnvironment>(NativeLibrary.GetExport(module, "rh_ppsspp_set_jni_env"));
            if (setEnvironment(Android.Runtime.JNIEnv.Handle) == 0)
                throw new IOException("PPSSPP could not connect to the Android Java runtime.");
            _ready = true;
        }
        finally { Gate.Release(); }
    }
}
