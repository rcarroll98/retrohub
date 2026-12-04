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
        return new RetroHubSurface(context);
    }

    protected override void ConnectHandler(RetroHubSurface platformView)
    {
        base.ConnectHandler(platformView);
        _ready = (handle, width, height) => VirtualView.SetSurface(handle, width, height);
        platformView.WindowReady += _ready;
        _fullscreenChanged = (_, _) => ApplyFullscreen(VirtualView.FillWindow);
        VirtualView.FillWindowChanged += _fullscreenChanged;
        ApplyFullscreen(VirtualView.FillWindow);
    }

    protected override void DisconnectHandler(RetroHubSurface platformView)
    {
        if (_ready is not null)
            platformView.WindowReady -= _ready;
        _ready = null;
        if (_fullscreenChanged is not null)
            VirtualView.FillWindowChanged -= _fullscreenChanged;
        _fullscreenChanged = null;
        ApplyFullscreen(false);
        base.DisconnectHandler(platformView);
    }

    private static void ApplyFullscreen(bool enabled)
    {
        if (Microsoft.Maui.ApplicationModel.Platform.CurrentActivity is MainActivity activity)
            activity.SetGameFullscreen(enabled);
    }
}

public sealed class RetroHubSurface : SurfaceView, ISurfaceHolderCallback
{
    public event Action<nint, int, int>? WindowReady;

    public RetroHubSurface(Context context) : base(context)
    {
        KeepScreenOn = true;
        Holder?.AddCallback(this);
    }

    public void SurfaceCreated(ISurfaceHolder holder) => Publish(holder, 0, 0);

    public void SurfaceChanged(ISurfaceHolder holder, Format format, int width, int height) => Publish(holder, width, height);

    public void SurfaceDestroyed(ISurfaceHolder holder) => WindowReady?.Invoke(0, 0, 0);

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
