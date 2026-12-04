using CoreGraphics;
using Foundation;
using Microsoft.Maui.Dispatching;
using Microsoft.Maui.Handlers;
using ObjCRuntime;
using RetroHub.Sync;
using UIKit;

namespace RetroHub.App;

public class EmulatorViewHandler : ViewHandler<EmulatorView, UIView>
{
    public static IPropertyMapper<EmulatorView, EmulatorViewHandler> Mapper { get; } =
        new PropertyMapper<EmulatorView, EmulatorViewHandler>(ViewMapper);

    private UIView? _view;
    private FullscreenBackOverlay? _overlay;
    private PlayOptionsOverlay? _options;
    private IDispatcherTimer? _optionsTimer;
    private bool _connected;
    private int _layoutDepth;

    public EmulatorViewHandler() : base(Mapper)
    {
    }

    protected override UIView CreatePlatformView() => new HostView { BackgroundColor = UIColor.Black };

    protected override void ConnectHandler(UIView platformView)
    {
        base.ConnectHandler(platformView);
        _view = platformView;
        _connected = true;
        if (platformView is HostView host)
            host.LaidOut = OnPlatformLayout;
        _overlay = new FullscreenBackOverlay(() => VirtualView.NotifyPointer(), () => VirtualView.NotifyBackClick());
        _overlay.Attach(platformView);
        _options = new PlayOptionsOverlay(index => VirtualView.NotifyOptionClick(index));
        _options.Attach(platformView);
        VirtualView.SizeChanged += OnSizeChanged;
        VirtualView.FillWindowChanged += OnFillWindowChanged;
        VirtualView.BackOverlayChanged += OnBackOverlayChanged;
        VirtualView.OptionsChanged += OnOptionsChanged;
        Publish();
        SyncFullscreenBack();
        SyncOptions();
        EnsureOptionsTimer();
    }

    protected override void DisconnectHandler(UIView platformView)
    {
        _connected = false;
        VirtualView.SizeChanged -= OnSizeChanged;
        VirtualView.FillWindowChanged -= OnFillWindowChanged;
        VirtualView.BackOverlayChanged -= OnBackOverlayChanged;
        VirtualView.OptionsChanged -= OnOptionsChanged;
        if (_optionsTimer is not null)
        {
            _optionsTimer.Stop();
            _optionsTimer = null;
        }
        _overlay?.Dispose();
        _overlay = null;
        _options?.Dispose();
        _options = null;
        if (platformView is HostView host)
            host.LaidOut = null;
        _view = null;
        base.DisconnectHandler(platformView);
    }

    private void OnSizeChanged(object? sender, EventArgs e) =>
        _view?.BeginInvokeOnMainThread(OnPlatformLayout);

    private void OnFillWindowChanged(object? sender, EventArgs e)
    {
        _overlay?.SetWatching(VirtualView.FillWindow, VirtualView.Dispatcher);
        // The click is still inside the display-link commit. Resizing the play
        // view here dirties that commit, and the next layout pass dirties it
        // again, so the commit never returns and the window freezes.
        _view?.BeginInvokeOnMainThread(OnPlatformLayout);
    }

    private void OnBackOverlayChanged(object? sender, EventArgs e) => SyncFullscreenBack();

    private void OnOptionsChanged(object? sender, EventArgs e) => SyncOptions();

    private void OnPlatformLayout()
    {
        if (!_connected || _layoutDepth > 0 || _view is null)
            return;
        _layoutDepth++;
        try
        {
            if (VirtualView.FillWindow)
                CoverVisible(_view);
            else
            {
                RestoreScroll(_view);
                FillPlay(_view);
            }
            if (_view.Window is UIWindow window && !_view.IsFirstResponder &&
                (VirtualView.FillWindow || window.RootViewController?.PresentedViewController is null))
                _view.BecomeFirstResponder();
            Publish();
            if (_view.Bounds.Width >= 2 && _view.Bounds.Height >= 2)
            {
                var host = EmulatorSession.PlaceHostView(_view.Handle);
                _options?.NotePicture(host);
                PlayOptionsOverlay.FitPicture(host, _view);
            }
            SyncFullscreenBack();
            SyncOptions();
            if (_view.Window is UIWindow keyWindow && !_view.IsFirstResponder &&
                (VirtualView.FillWindow || keyWindow.RootViewController?.PresentedViewController is null))
                _view.BecomeFirstResponder();
        }
        finally
        {
            _layoutDepth--;
        }
    }

    private void SyncFullscreenBack()
    {
        if (_overlay is null || _view is null)
            return;
        var show = _connected && VirtualView.FillWindow && VirtualView.BackOverlayVisible;
        var drawn = _overlay.Present(show);
        VirtualView.ApplyNativeBackOverlay(drawn);
    }

    private void SyncOptions()
    {
        if (_options is null || _view is null)
            return;
        var drawn = _connected && _options.Present(VirtualView.Options);
        VirtualView.ApplyNativeOptions(drawn);
    }

    private void EnsureOptionsTimer()
    {
        if (_optionsTimer is not null)
            return;
        var dispatcher = VirtualView?.Dispatcher;
        if (dispatcher is null)
            return;
        _optionsTimer = dispatcher.CreateTimer();
        _optionsTimer.Interval = TimeSpan.FromMilliseconds(250);
        _optionsTimer.IsRepeating = true;
        _optionsTimer.Tick += (_, _) =>
        {
            if (!_connected || VirtualView?.Options is not { Visible: true })
                return;
            SyncOptions();
        };
        _optionsTimer.Start();
    }

    private void Publish()
    {
        if (_view is null)
            return;
        var scale = UIScreen.MainScreen.Scale;
        VirtualView.SetSurface(_view.Handle, (int)(_view.Bounds.Width * scale), (int)(_view.Bounds.Height * scale));
    }

    // The picture is an NSView positioned from this view's bounds. Fullscreen
    // covers the page viewport. That viewport sits under the title bar. Using
    // the whole window instead makes the scroll content 41pt taller than the
    // page, and Catalyst then draws a scroller across the picture. This runs
    // on the turn after the display-link commit, so the viewport size is
    // already final and writing it does not dirty the commit.
    private static void CoverVisible(UIView view)
    {
        var parent = view.Superview;
        if (parent is null || view.Window is not UIWindow window)
            return;
        UIScrollView? pageScroll = null;
        for (var ancestor = (UIView?)parent; ancestor is not null; ancestor = ancestor.Superview)
        {
            if (ancestor is not UIScrollView scroll)
                continue;
            pageScroll ??= scroll;
            scroll.ScrollEnabled = false;
            scroll.Bounces = false;
            scroll.ShowsVerticalScrollIndicator = false;
            scroll.ShowsHorizontalScrollIndicator = false;
            if (Math.Abs((double)scroll.ContentOffset.X) > 0.5 || Math.Abs((double)scroll.ContentOffset.Y) > 0.5)
                scroll.SetContentOffset(CGPoint.Empty, false);
        }
        var target = window.ConvertRectToView(window.Bounds, parent);
        if (pageScroll is not null)
        {
            var visible = pageScroll.ConvertRectToView(pageScroll.Bounds, parent);
            var clipped = CGRect.Intersect(target, visible);
            if (clipped.Width >= target.Width * 0.8 && clipped.Height >= target.Height * 0.8)
                target = clipped;
            // The scroll view starts under the title bar. The stack is still the
            // full window tall, so the content sticks out by that strip and
            // Catalyst keeps a scroller on the picture.
            if (parent.Superview == pageScroll)
            {
                var viewport = pageScroll.Bounds;
                var content = parent.Frame;
                var extra = content.Height - viewport.Height;
                if (extra > 0.5 && extra < 80 && viewport.Width > 2 && viewport.Height > 2)
                    parent.Frame = new CGRect(0, 0, viewport.Width, viewport.Height);
            }
            // The content view can already be the viewport while contentSize
            // stays the window height. That stale size is what keeps the scroller.
            pageScroll.ContentSize = pageScroll.Bounds.Size;
            foreach (var sub in pageScroll.Subviews)
            {
                if (sub.Class.Name?.Contains("Scroller") == true)
                    sub.Hidden = true;
            }
        }
        if (target.Width < 2 || target.Height < 2 || Same(view.Frame, target))
            return;
        view.Frame = target;
    }

    // Windowed play uses the page viewport, the same rectangle fullscreen
    // covers once the title bar is gone. A view left in a short or narrow
    // slot is what pillarboxes the picture into a column.
    private static void FillPlay(UIView view)
    {
        var parent = view.Superview;
        if (parent is null)
            return;
        var target = parent.Bounds;
        for (var ancestor = (UIView?)parent; ancestor is not null; ancestor = ancestor.Superview)
        {
            if (ancestor is not UIScrollView scroll)
                continue;
            var visible = scroll.ConvertRectToView(scroll.Bounds, parent);
            if (visible.Width >= 2 && visible.Height >= 2)
                target = visible;
            break;
        }
        if (target.Width < 2 || target.Height < 2)
            return;
        var frame = view.Frame;
        var shortSlot = frame.Width < target.Width - 8 || frame.Height < target.Height - 8;
        if (!shortSlot || Same(frame, target))
            return;
        view.Frame = target;
    }

    private static void RestoreScroll(UIView view)
    {
        var parent = view.Superview;
        if (parent is null)
            return;
        for (var ancestor = (UIView?)parent; ancestor is not null; ancestor = ancestor.Superview)
        {
            if (ancestor is not UIScrollView scroll)
                continue;
            scroll.ScrollEnabled = true;
            scroll.Bounces = true;
            scroll.ShowsVerticalScrollIndicator = true;
            scroll.ShowsHorizontalScrollIndicator = true;
        }
    }

    private static bool Same(CGRect a, CGRect b) =>
        Math.Abs((double)a.X - (double)b.X) < 0.5 &&
        Math.Abs((double)a.Y - (double)b.Y) < 0.5 &&
        Math.Abs((double)a.Width - (double)b.Width) < 0.5 &&
        Math.Abs((double)a.Height - (double)b.Height) < 0.5;

    sealed class HostView : UIView
    {
        public Action? LaidOut;
        bool _layoutQueued;

        public override bool CanBecomeFirstResponder => true;

        public override UIKeyCommand[] KeyCommands => new[]
        {
            UIKeyCommand.Create(UIKeyCommand.Escape, 0, new Selector("rhPlayEscape:")),
            UIKeyCommand.Create(new NSString("f"), UIKeyModifierFlags.Command | UIKeyModifierFlags.Shift, new Selector("rhPlayFullscreen:"))
        };

        public override void LayoutSubviews()
        {
            base.LayoutSubviews();
            if (LaidOut is null || _layoutQueued)
                return;
            // This method runs inside the display-link transaction. Placing the
            // host or resizing this view on that stack marks the layer dirty
            // before the transaction commits, and Core Animation lays it out
            // again forever. Fullscreen then never paints and the main thread
            // stops handling clicks. Do the work on the next turn.
            _layoutQueued = true;
            BeginInvokeOnMainThread(() =>
            {
                _layoutQueued = false;
                LaidOut?.Invoke();
            });
        }

        [Export("rhPlayEscape:")]
        void RhPlayEscape(UIKeyCommand command) => ControllerNavigation.Back();

        [Export("rhPlayFullscreen:")]
        void RhPlayFullscreen(UIKeyCommand command) => ControllerNavigation.ToggleFullscreen();
    }
}
