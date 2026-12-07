namespace RetroHub.App;

internal sealed class PlayOptionsState
{
    public bool Visible { get; init; }
    public string Note { get; init; } = "";
    public string Status { get; init; } = "";
    public string? Folder { get; init; }
    public IReadOnlyList<string> Buttons { get; init; } = Array.Empty<string>();
    public int Focused { get; init; } = -1;
}

public class EmulatorView : View
{
    private bool _fillWindow;
    private bool _backOverlayVisible;
    private bool _hostPresenting;

#if ANDROID
    internal float PreferredFrameRate { get; set; }
    internal Action<short, short, bool>? WiiUGamePadTouch { get; set; }
#endif

    public nint Surface { get; private set; }
    public int SurfaceWidth { get; private set; }
    public int SurfaceHeight { get; private set; }

    public event EventHandler? SurfaceChanged;
    public event EventHandler? FillWindowChanged;
    internal event EventHandler? PointerActivity;
    internal event EventHandler? BackOverlayChanged;
    internal event EventHandler? BackOverlayClicked;
    internal event EventHandler? OptionsChanged;
    internal event EventHandler? NativeOptionsChanged;
    internal event EventHandler? HostPresentingChanged;
    internal event EventHandler<int>? OptionClicked;

    internal Button? BackOverlay { get; set; }
    internal PlayOptionsState? Options { get; private set; }
    internal bool NativeOptionsDrawn { get; private set; }

    // Windows shows an owned popup over the play view only while a core is
    // drawing. Until then the page's own status and buttons stay visible.
    internal bool HostPresenting
    {
        get => _hostPresenting;
        set
        {
            if (_hostPresenting == value)
                return;
            _hostPresenting = value;
            HostPresentingChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool FillWindow
    {
        get => _fillWindow;
        set
        {
            if (_fillWindow == value)
                return;
            _fillWindow = value;
            FillWindowChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    // Fullscreen draws the game in an NSView above this control. The page asks
    // for a Back chip; the Mac handler paints the one the pointer can hit.
    internal bool BackOverlayVisible
    {
        get => _backOverlayVisible;
        set
        {
            if (_backOverlayVisible == value)
                return;
            _backOverlayVisible = value;
            BackOverlayChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    internal void NotifyPointer() => PointerActivity?.Invoke(this, EventArgs.Empty);

    internal void NotifyBackClick() => BackOverlayClicked?.Invoke(this, EventArgs.Empty);

    internal void SetOptions(PlayOptionsState state)
    {
        Options = state;
        OptionsChanged?.Invoke(this, EventArgs.Empty);
    }

    internal void ApplyNativeOptions(bool drawn)
    {
        if (NativeOptionsDrawn == drawn)
            return;
        NativeOptionsDrawn = drawn;
        NativeOptionsChanged?.Invoke(this, EventArgs.Empty);
    }

    internal void NotifyOptionClick(int index) => OptionClicked?.Invoke(this, index);

    internal event EventHandler? HostSizeChanged;

    internal void NotifyHostSize() => HostSizeChanged?.Invoke(this, EventArgs.Empty);

    internal void ApplyNativeBackOverlay(bool drawn)
    {
        if (BackOverlay is null)
            return;
        BackOverlay.Opacity = drawn ? 0 : 1;
        BackOverlay.InputTransparent = drawn;
        // The AppKit chip handles the click. Leaving this button enabled would
        // make it the only controller target while the play form is hidden.
        BackOverlay.IsEnabled = !drawn;
    }

    public void SetSurface(nint surface, int width, int height)
    {
        var changed = false;
        if (surface != Surface)
        {
            Surface = surface;
            changed = true;
        }
        if (width > 0 && width != SurfaceWidth)
        {
            SurfaceWidth = width;
            changed = true;
        }
        if (height > 0 && height != SurfaceHeight)
        {
            SurfaceHeight = height;
            changed = true;
        }
        // Losing the window matters as much as receiving one. In particular,
        // Dolphin must pause/detach before Android abandons its BufferQueue.
        if (changed && (Surface == 0 || (SurfaceWidth > 0 && SurfaceHeight > 0)))
            SurfaceChanged?.Invoke(this, EventArgs.Empty);
    }
}
