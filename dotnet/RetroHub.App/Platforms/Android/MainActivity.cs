using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;

namespace RetroHub.App;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    const int FolderRequest = 21064;
    const int XboxRequest = 21065;
    const int Xbox360Request = 21066;
    TaskCompletionSource<long>? _xbox;
    TaskCompletionSource<(long PlayedMs, bool CleanStop)>? _xbox360;

    internal async Task<long> RunXbox360Async(string game, AppState state, string gameId, bool resumeLatest)
    {
#if RETROHUB_XENDROID
        if (_xbox360 is not null) throw new InvalidOperationException("An Xbox 360 game is already open.");
        var pending = new TaskCompletionSource<(long PlayedMs, bool CleanStop)>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var intent = new Intent();
        intent.SetClassName(PackageName!, "local.retrohub.emulation.Xbox360PlayerActivity");
        intent.PutExtra("game", game);
        intent.PutExtra("controller", AndroidControllerInputHasGamepad());
        using var states = new AndroidXbox360States(state, gameId, game, resumeLatest);
        intent.PutExtra("stateHost", states.Endpoint);
        _xbox360 = pending;
        try
        {
            var title = await Task.Run(() => ReadXbox360Title(game));
            if (title is uint id) intent.PutExtra("titleId", id.ToString("X8"));
            StartActivityForResult(intent, Xbox360Request);
        }
        catch { _xbox360 = null; throw; }
        var result = await pending.Task;
        if (result.CleanStop) await states.SyncNormalSaveOnExitAsync();
        return result.PlayedMs;
#else
        await Task.CompletedTask;
        throw new InvalidOperationException("Xendroid+ is unavailable in this RetroHub build.");
#endif
    }

#if RETROHUB_XENDROID
    static uint? ReadXbox360Title(string game)
    {
        if (!game.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
            return RetroHub.Sync.XboxDisc.ReadXbox360TitleId(game);
        try
        {
            using var file = AndroidGameLibrary.Open(game, 8192);
            return RetroHub.Sync.XboxDisc.ReadXbox360TitleId(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
            or Java.IO.IOException or Java.Lang.RuntimeException)
        {
            Android.Util.Log.Info("RetroHubXbox360", $"Could not read the title header: {ex.Message}");
            return null;
        }
    }

    private static bool AndroidControllerInputHasGamepad() => InputDevice.GetDeviceIds()?
        .Any(id => InputDevice.GetDevice(id)?.SupportsSource(InputSourceType.Gamepad) == true) == true;
#endif
    public Task<long> RunXboxAsync(string game, string save, string gameId, string deviceId)
    {
        if (_xbox is not null) throw new InvalidOperationException("An Xbox game is already open.");
        _xbox = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var intent = new Intent(this, typeof(XboxPlayerActivity));
        intent.PutExtra("game", game); intent.PutExtra("save", save);
        intent.PutExtra("gameId",gameId);intent.PutExtra("deviceId",deviceId);
        intent.PutExtra("catalog",Path.Combine(FileSystem.Current.AppDataDirectory,"retrohub.db"));
        StartActivityForResult(intent, XboxRequest); return _xbox.Task;
    }
    TaskCompletionSource<Android.Net.Uri?>? _folder;
    readonly AndroidControllerInput _controllers = new();
    Microsoft.Maui.Dispatching.IDispatcherTimer? _controllerTimer;
    private bool _resumed;
    private bool _focused;

    private void UpdatePspFocus()
    {
        if (ControllerNavigation.PlayEngine() == RetroHub.Sync.EmulatorEngine.Ppsspp)
            RetroHub.Sync.EmulatorSession.SetPspHostActive(_resumed && _focused);
    }

    internal void ApplyImmersiveMode()
    {
        var window = Window;
        if (window is null) return;
        AndroidX.Core.View.WindowCompat.SetDecorFitsSystemWindows(window, false);
        var decor = window.DecorView;
        if (decor is null) return;
        var bars = AndroidX.Core.View.WindowCompat.GetInsetsController(window, decor);
        if (bars is null) return;
        bars.SystemBarsBehavior = AndroidX.Core.View.WindowInsetsControllerCompat.BehaviorShowTransientBarsBySwipe;
        bars.Hide(AndroidX.Core.View.WindowInsetsCompat.Type.SystemBars());
        var attributes = window.Attributes;
        if (attributes is not null && attributes.LayoutInDisplayCutoutMode != LayoutInDisplayCutoutMode.ShortEdges)
        {
            attributes.LayoutInDisplayCutoutMode = LayoutInDisplayCutoutMode.ShortEdges;
            window.Attributes = attributes;
            decor.RequestApplyInsets();
        }
    }

    public override void OnWindowFocusChanged(bool hasFocus)
    {
        _focused = hasFocus;
        UpdatePspFocus();
        base.OnWindowFocusChanged(hasFocus);
        // System panels can take focus without pausing the activity. A release
        // delivered to that panel must not leave menu repeat or game input held.
        _controllers.SetWindowFocus(hasFocus);
        // Reapplying Window.Attributes here relayouts the SurfaceView while the
        // notification panel is handing it back. Only restore hidden bars.
        if (hasFocus && Window is { DecorView: { } decor } window)
            AndroidX.Core.View.WindowCompat.GetInsetsController(window, decor)?.Hide(
                AndroidX.Core.View.WindowInsetsCompat.Type.SystemBars());
    }
    protected override void OnResume()
    {
        base.OnResume();
        _resumed = true;
        UpdatePspFocus();
        ApplyImmersiveMode();
        (GetSystemService(InputService) as Android.Hardware.Input.InputManager)?.RegisterInputDeviceListener(_controllers, null);
        if (_controllerTimer is null)
        {
            _controllerTimer = Microsoft.Maui.Controls.Application.Current!.Dispatcher.CreateTimer();
            _controllerTimer.Interval = TimeSpan.FromMilliseconds(16);
            _controllerTimer.Tick += (_, _) => _controllers.Pulse();
        }
        _controllerTimer.Start();
    }
    protected override void OnPause()
    {
        _resumed = false;
        UpdatePspFocus();
        _controllerTimer?.Stop();
        _controllers.Reset();
        (GetSystemService(InputService) as Android.Hardware.Input.InputManager)?.UnregisterInputDeviceListener(_controllers);
        base.OnPause();
    }
    public override bool DispatchGenericMotionEvent(MotionEvent? e) => e is not null && _controllers.Motion(e) || base.DispatchGenericMotionEvent(e);

    public Task<Android.Net.Uri?> PickFolderAsync()
    {
        var pending = new TaskCompletionSource<Android.Net.Uri?>();
        var previous = Interlocked.Exchange(ref _folder, pending);
        previous?.TrySetResult(null);
        var intent = new Intent(Intent.ActionOpenDocumentTree);
        intent.AddFlags(ActivityFlags.GrantPersistableUriPermission | ActivityFlags.GrantReadUriPermission);
        StartActivityForResult(intent, FolderRequest);
        return pending.Task;
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode == Xbox360Request)
        {
            var player = Interlocked.Exchange(ref _xbox360, null);
            if (resultCode == Result.Ok)
                player?.TrySetResult((data?.GetLongExtra("playedMs", 0) ?? 0, data?.GetBooleanExtra("cleanStop", false) == true));
            else player?.TrySetException(new IOException(data?.GetStringExtra("error") ?? "The Xbox 360 player closed unexpectedly."));
            return;
        }
        if (requestCode == XboxRequest)
        {
            var xbox = Interlocked.Exchange(ref _xbox, null);
            if (resultCode == Result.Ok) xbox?.TrySetResult(data?.GetLongExtra("playedMs", 0) ?? 0);
            else xbox?.TrySetException(new IOException(data?.GetStringExtra("error") ?? "Xbox player closed unexpectedly; existing saves remain on this device."));
            return;
        }
        if (requestCode != FolderRequest)
            return;
        var pending = Interlocked.Exchange(ref _folder, null);
        if (pending is null)
            return;
        if (resultCode != Result.Ok || data?.Data is null)
        {
            pending.TrySetResult(null);
            return;
        }
        var flags = data.Flags & (ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission);
        if (flags != 0)
        {
            try
            {
                ContentResolver?.TakePersistableUriPermission(data.Data, flags);
            }
            catch (Exception)
            {
            }
        }
        pending.TrySetResult(data.Data);
    }

    public override bool DispatchKeyEvent(KeyEvent? e)
    {
        if (e is null) return base.DispatchKeyEvent(e);
        if (_controllers.Key(e)) return true;
        if (e.Action == KeyEventActions.Down)
        {
            var code = e.KeyCode;
            var repeat = e.RepeatCount > 0;
            if (code is Keycode.DpadLeft or Keycode.DpadRight or Keycode.DpadUp or Keycode.DpadDown)
            {
                var horizontal = code is Keycode.DpadLeft or Keycode.DpadRight;
                var backward = code is Keycode.DpadLeft or Keycode.DpadUp;
                if (ControllerNavigation.Move(backward ? -1 : 1, horizontal))
                    return true;
            }
            else if (!repeat && code is Keycode.ButtonA or Keycode.DpadCenter or Keycode.Enter or Keycode.NumpadEnter)
            {
                if (ControllerNavigation.Activate())
                    return true;
            }
            else if (!repeat && code is Keycode.ButtonB)
            {
                if (ControllerNavigation.Back())
                    return true;
            }
        }
        return base.DispatchKeyEvent(e);
    }
}
