using Android.Content;
using Android.Graphics;
using Android.Runtime;
using Android.Views;
using Microsoft.Maui.Handlers;

namespace RetroHub.App;

public class EmulatorViewHandler : ViewHandler<EmulatorView, RetroHubSurface>
{
    public static IPropertyMapper<EmulatorView, EmulatorViewHandler> Mapper { get; } =
        new PropertyMapper<EmulatorView, EmulatorViewHandler>(ViewMapper)
        {
            // SurfaceView displays a separate native buffer behind the app window.
            // A MAUI background paints over its transparent opening and hides the game.
            [nameof(IView.Background)] = (handler, _) => handler.PlatformView.Background = null,
        };

    private Action<nint, int, int>? _ready;
    private EventHandler? _fullscreenChanged;

    public EmulatorViewHandler() : base(Mapper)
    {
    }

    protected override RetroHubSurface CreatePlatformView()
    {
        var context = MauiContext?.Context ?? throw new InvalidOperationException("Android context is missing.");
        return new RetroHubSurface(context, VirtualView.PreferredFrameRate, VirtualView.WiiUGamePadTouch);
    }

    protected override void ConnectHandler(RetroHubSurface platformView)
    {
        base.ConnectHandler(platformView);
        _ready = (handle, width, height) => VirtualView.SetSurface(handle, width, height);
        platformView.WindowReady += _ready;
        _fullscreenChanged = (_, _) => ApplyImmersiveMode();
        VirtualView.FillWindowChanged += _fullscreenChanged;
        ApplyImmersiveMode();
    }

    protected override void DisconnectHandler(RetroHubSurface platformView)
    {
        if (_ready is not null)
            platformView.WindowReady -= _ready;
        _ready = null;
        if (_fullscreenChanged is not null)
            VirtualView.FillWindowChanged -= _fullscreenChanged;
        _fullscreenChanged = null;
        ApplyImmersiveMode();
        base.DisconnectHandler(platformView);
    }

    private static void ApplyImmersiveMode()
    {
        if (Microsoft.Maui.ApplicationModel.Platform.CurrentActivity is MainActivity activity)
            activity.ApplyImmersiveMode();
    }
}

public sealed class RetroHubSurface : SurfaceView, ISurfaceHolderCallback
{
    private readonly float _preferredFrameRate;
    private readonly Action<short, short, bool>? _gamePadTouch;
    public event Action<nint, int, int>? WindowReady;

    public RetroHubSurface(Context context, float preferredFrameRate = 0, Action<short, short, bool>? gamePadTouch = null) : base(context)
    {
        _preferredFrameRate = preferredFrameRate;
        _gamePadTouch = gamePadTouch;
        KeepScreenOn = true;
        Holder?.AddCallback(this);
    }

    public void SurfaceCreated(ISurfaceHolder holder)
    {
        // Match PPSSPP's Android surface hint for its nominal 60 Hz video.
        if (_preferredFrameRate > 0 && OperatingSystem.IsAndroidVersionAtLeast(30)
            && holder.Surface is { IsValid: true } surface)
            surface.SetFrameRate(_preferredFrameRate, (int)SurfaceFrameRateCompatibility.Default);
        Publish(holder, 0, 0);
    }

    public void SurfaceChanged(ISurfaceHolder holder, Format format, int width, int height) => Publish(holder, width, height);

    public void SurfaceDestroyed(ISurfaceHolder holder)
    {
        _gamePadTouch?.Invoke(0, 0, false);
        WindowReady?.Invoke(0, 0, 0);
    }

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (_gamePadTouch is null || e is null || Width <= 0 || Height <= 0)
            return base.OnTouchEvent(e);

        // Match the fitted Cemu picture so the side bars are outside the GamePad.
        const float aspect = 16f / 9f;
        var width = Math.Min(Width, Height * aspect);
        var height = Math.Min(Height, Width / aspect);
        var x = (e.GetX() - (Width - width) / 2) / width;
        var y = (e.GetY() - (Height - height) / 2) / height;
        var pressed = (e.ActionMasked is MotionEventActions.Down or MotionEventActions.Move)
            && x >= 0 && x < 1 && y >= 0 && y < 1;
        _gamePadTouch((short)(Math.Clamp(x * 2 - 1, -1, 1) * short.MaxValue),
            (short)(Math.Clamp(y * 2 - 1, -1, 1) * short.MaxValue), pressed);
        return true;
    }

    private void Publish(ISurfaceHolder holder, int width, int height)
    {
        var surface = holder.Surface;
        if (surface is null)
        {
            WindowReady?.Invoke(0, 0, 0);
            return;
        }
        WindowReady?.Invoke(AndroidWindow.FromSurface(JNIEnv.Handle, surface.Handle), width, height);
    }
}

static class AndroidWindow
{
    [System.Runtime.InteropServices.DllImport("android", EntryPoint = "ANativeWindow_fromSurface")]
    public static extern nint FromSurface(nint env, nint surface);
}
