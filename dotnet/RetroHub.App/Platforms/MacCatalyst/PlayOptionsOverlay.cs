using System.Reflection;
using System.Runtime.InteropServices;
using CoreGraphics;
using Foundation;
using ObjCRuntime;
using UIKit;

namespace RetroHub.App;

// The game picture is an NSView above UIKit. A UIKit control stays under it,
// so these actions are an AppKit panel on the window content view, ordered
// above that picture and centered on it. Flat type, no glow. The picture
// keeps running underneath. A second press of the PlayStation button hides
// the panel.
sealed class PlayOptionsOverlay : IDisposable
{
    const string PanelMark = "PlayOptions";

    readonly OptionsTarget _target = new();
    readonly Action<int> _onClick;
    readonly List<NSObject> _buttons = new();
    readonly List<NSString> _held = new();
    NSObject? _panel;
    NSObject? _status;
    UIView? _host;
    IntPtr _picture;
    string? _logged;
    bool _disposed;

    public PlayOptionsOverlay(Action<int> onClick)
    {
        _onClick = onClick;
        _target.Clicked = index =>
        {
            if (!_disposed)
                _onClick(index);
        };
    }

    public void Attach(UIView host) => _host = host;

    // PlaceHostView returns the RHMetalHostView that owns the picture. The
    // plate has to be a later sibling of that view; a UIKit view cannot cover it.
    public void NotePicture(IntPtr picture)
    {
        if (picture != IntPtr.Zero)
            _picture = picture;
    }

    public bool Present(PlayOptionsState? state)
    {
        if (_disposed || _host is null)
            return false;
        try
        {
            if (state is not { Visible: true })
            {
                Hide();
                return false;
            }
            return Show(state);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Hide();
        _panel?.Dispose();
        _status?.Dispose();
        foreach (var button in _buttons)
            button.Dispose();
        _buttons.Clear();
        foreach (var held in _held)
            held.Dispose();
        _held.Clear();
        _target.Clicked = null;
        _target.Dispose();
        _panel = null;
        _status = null;
        _host = null;
    }

    // The hosted picture must occupy the play view. Fullscreen already does
    // that at 0,0 of the window. A picture view left at a smaller frame sits
    // in one side of the black slot. Grow the host to the play view; do not
    // shrink a host that already covers it.
    public static void FitPicture(IntPtr host, UIView? play)
    {
        if (host == IntPtr.Zero)
            return;
        try
        {
            CoverPlay(host, play);
            var bounds = AppKit.Bounds(host);
            if (bounds.Width < 2 || bounds.Height < 2)
                return;
            var target = new CGRect(bounds.X, bounds.Y, bounds.Width, bounds.Height);
            var subs = AppKit.Send(host, "subviews");
            if (subs == NativeHandle.Zero)
                return;
            var count = (long)AppKit.Count(subs);
            for (long i = 0; i < count; i++)
            {
                var view = AppKit.At(subs, i);
                if (view == NativeHandle.Zero)
                    continue;
                if (AppKit.IsMarked(view, PanelMark))
                    continue;
                var frame = AppKit.Frame(view);
                if (frame.Width < 64 || frame.Height < 64 || Near(frame, target))
                    continue;
                AppKit.SendUInt(view, "setAutoresizingMask:", 18);
                AppKit.SetFrame(view, target);
            }
        }
        catch (Exception)
        {
        }
    }

    // PlaceHostView sizes the picture from the UIView. If that frame is a
    // column or a short slot inside the play view, stretch the host to the
    // play view. The game's own 4:3 bars stay inside a full-bleed host.
    static void CoverPlay(IntPtr picture, UIView? play)
    {
        if (picture == IntPtr.Zero || play?.Window is null)
            return;
        var super = AppKit.Send(picture, "superview");
        if (super == NativeHandle.Zero)
            return;
        if (!TryPlayRect(play, super, out var target))
            return;
        if (target.Width < 64 || target.Height < 64)
            return;
        var frame = AppKit.Frame(picture);
        if (frame.Width >= target.Width - 4 && frame.Height >= target.Height - 4 &&
            frame.X <= target.X + 4 && frame.Y <= target.Y + 4 &&
            frame.X + frame.Width >= target.X + target.Width - 4 &&
            frame.Y + frame.Height >= target.Y + target.Height - 4)
            return;
        AppKit.SendUInt(picture, "setAutoresizingMask:", 18);
        AppKit.SetFrame(picture, target);
    }

    bool Show(PlayOptionsState state)
    {
        var picture = PictureView();
        var content = picture != NativeHandle.Zero
            ? AppKit.Send(picture, "superview")
            : ContentView();
        if (content == NativeHandle.Zero)
            return false;
        EnsureViews(state);
        if (_panel is null)
            return false;
        // Join the content view before painting. The layer does not exist
        // until the view is in the window, so a fill applied earlier is dropped
        // and the plate stays clear under the picture.
        Order(content, picture);
        Place(content, picture, state);
        StylePanel(_panel.Handle);
        Write(state);
        AppKit.SendBool(_panel.Handle, "setHidden:", false);
        AppKit.SendFloat(_panel.Handle, "setAlphaValue:", (NFloat)1);
        AppKit.SendBool(_panel.Handle, "setNeedsDisplay:", true);
        var layer = AppKit.Send(_panel.Handle, "layer");
        if (layer != NativeHandle.Zero)
            AppKit.SendFloat(layer, "setZPosition:", (NFloat)20);
        // Adding the view can replace the layer. Paint the one that is showing,
        // then leave it there so the next order does not throw that fill away.
        StylePanel(_panel.Handle);
        LogFrame(picture);
        return true;
    }

    void Order(NativeHandle content, NativeHandle picture)
    {
        if (_panel is null)
            return;
        if (AlreadyAbove(content, picture))
            return;
        if (picture != NativeHandle.Zero)
            AppKit.AddAbove(content, _panel.Handle, picture);
        else
            AppKit.AddAbove(content, _panel.Handle);
    }

    bool AlreadyAbove(NativeHandle content, NativeHandle picture)
    {
        if (_panel is null)
            return false;
        var super = AppKit.SendIf(_panel.Handle, "superview");
        if (super != content)
            return false;
        if (picture == NativeHandle.Zero)
            return true;
        var subs = AppKit.Send(content, "subviews");
        if (subs == NativeHandle.Zero)
            return false;
        long panelIndex = -1;
        long pictureIndex = -1;
        var count = (long)AppKit.Count(subs);
        for (long i = 0; i < count; i++)
        {
            var view = AppKit.At(subs, i);
            if (view == _panel.Handle)
                panelIndex = i;
            if (view == picture)
                pictureIndex = i;
        }
        return panelIndex >= 0 && panelIndex > pictureIndex;
    }

    NativeHandle PictureView()
    {
        if (_picture != IntPtr.Zero)
        {
            var view = (NativeHandle)_picture;
            var super = AppKit.SendIf(view, "superview");
            if (super != NativeHandle.Zero && AppKit.SendIf(view, "window") != NativeHandle.Zero)
                return view;
        }
        return FindPicture();
    }

    NativeHandle FindPicture()
    {
        var windows = AppKit.Send(AppKit.SharedApp(), "windows");
        if (windows == NativeHandle.Zero)
            return NativeHandle.Zero;
        var count = (long)AppKit.Count(windows);
        for (long i = 0; i < count; i++)
        {
            var window = AppKit.At(windows, i);
            if (window == NativeHandle.Zero || !AppKit.IsWindow(window) || !AppKit.Flag(window, "isVisible"))
                continue;
            var frame = AppKit.Frame(window);
            if (frame.X < -2000 || frame.Width < 64 || frame.Height < 64)
                continue;
            var content = AppKit.Send(window, "contentView");
            var subs = AppKit.Send(content, "subviews");
            if (subs == NativeHandle.Zero)
                continue;
            var subCount = (long)AppKit.Count(subs);
            for (long j = 0; j < subCount; j++)
            {
                var view = AppKit.At(subs, j);
                if (IsPicture(view))
                    return view;
            }
        }
        return NativeHandle.Zero;
    }

    static bool IsPicture(NativeHandle view)
    {
        var name = AppKit.SendIf(view, "className");
        if (name == NativeHandle.Zero)
            return false;
        return AppKit.SameText(name, "RHMetalHostView");
    }

    void LogFrame(NativeHandle picture)
    {
        if (_panel is null)
            return;
        var frame = AppKit.Frame(_panel.Handle);
        var key = $"{frame.X:0},{frame.Y:0},{frame.Width:0},{frame.Height:0}";
        if (key == _logged)
            return;
        _logged = key;
        var shown = picture == NativeHandle.Zero ? new CGRect(0, 0, 0, 0) : AppKit.Frame(picture);
        Console.WriteLine(
            $"RetroHub play options {frame.X:0},{frame.Y:0} {frame.Width:0}x{frame.Height:0} picture {shown.X:0},{shown.Y:0} {shown.Width:0}x{shown.Height:0}");
    }

    void Hide()
    {
        if (_panel is null)
            return;
        AppKit.SendVoid(_panel.Handle, "removeFromSuperview");
    }

    void EnsureViews(PlayOptionsState state)
    {
        if (_panel is null)
        {
            var created = AppKit.CreateView(new CGRect(0, 0, 10, 10));
            if (created == NativeHandle.Zero)
                return;
            _panel = Runtime.GetNSObject<NSObject>(created);
            if (_panel is null)
                return;
            var mark = Keep(PanelMark);
            AppKit.Send(_panel.Handle, "setAccessibilityIdentifier:", mark.Handle);
        }
        _status ??= Label();
        if (_panel is null)
            return;
        StylePanel(_panel.Handle);
        while (_buttons.Count < state.Buttons.Count)
        {
            var button = CreateButton(_buttons.Count);
            if (button is null)
                break;
            _buttons.Add(button);
            AppKit.AddAbove(_panel!.Handle, button.Handle);
        }
    }

    void Write(PlayOptionsState state)
    {
        var status = OneLine(state.Status);
        SetText(_status, status.Length == 0 ? " " : status);
        if (_status is not null)
        {
            var font = AppKit.Font((NFloat)Px(16), 0);
            AppKit.Send(_status.Handle, "setFont:", font);
            AppKit.SendBool(_status.Handle, "setHidden:", status.Length == 0);
        }
        for (var i = 0; i < _buttons.Count; i++)
        {
            var title = i < state.Buttons.Count ? state.Buttons[i] : "";
            var primary = title == "Start";
            var focused = i == state.Focused;
            StyleButton(_buttons[i].Handle, title, primary, focused);
            AppKit.SendBool(_buttons[i].Handle, "setHidden:", i >= state.Buttons.Count);
        }
    }

    // The panel lives on the window content view, in the same point space as
    // the fullscreen Back chip. Chrome.AppKit is the 2× step. Centering uses
    // the picture's rect, then the panel is clamped to the window so a wide
    // 2× row cannot slide off the left edge.
    void Place(NativeHandle content, NativeHandle pictureView, PlayOptionsState state)
    {
        if (_panel is null)
            return;
        var window = AppKit.Bounds(content);
        if (window.Width < 2 || window.Height < 2)
            return;
        // The hosted picture's frame is already in this content view. Centering
        // on that rect keeps the plate on the game. A UIKit conversion can land
        // outside the window, which is why the plate used to miss the screen.
        var picture = pictureView != NativeHandle.Zero ? AppKit.Frame(pictureView) : window;
        if (picture.Width < 2 || picture.Height < 2)
            picture = window;
        picture = Intersect(picture, window);
        if (picture.Width < 2 || picture.Height < 2)
            picture = window;
        NFloat pad = (NFloat)Px(16);
        NFloat gap = (NFloat)Px(8);
        NFloat line = (NFloat)Px(22);
        NFloat buttonHeight = (NFloat)Px(44);
        NFloat margin = (NFloat)Px(16);
        var safe = Inset(window, margin);
        if (safe.Width < (NFloat)Px(88) || safe.Height < buttonHeight)
            safe = window;
        var innerMax = safe.Width - pad * 2;
        if (innerMax < 8)
            innerMax = safe.Width;
        var shown = Math.Min(_buttons.Count, state.Buttons.Count);
        var widths = new NFloat[shown];
        var rows = new List<List<int>>();
        var row = new List<int>();
        NFloat used = 0;
        for (var i = 0; i < shown; i++)
        {
            AppKit.SendVoid(_buttons[i].Handle, "sizeToFit");
            var fitted = AppKit.Frame(_buttons[i].Handle);
            var width = (NFloat)Math.Max((double)fitted.Width + Px(8), Px(88));
            if (width > innerMax)
                width = innerMax;
            widths[i] = width;
            if (row.Count > 0 && used + width > innerMax)
            {
                rows.Add(row);
                row = new List<int>();
                used = 0;
            }
            row.Add(i);
            used += width + gap;
        }
        if (row.Count > 0)
            rows.Add(row);
        if (rows.Count == 0)
            return;
        NFloat contentWidth = 0;
        foreach (var lineRow in rows)
        {
            NFloat rowWidth = 0;
            foreach (var index in lineRow)
                rowWidth += widths[index];
            if (lineRow.Count > 1)
                rowWidth += gap * (lineRow.Count - 1);
            if (rowWidth > contentWidth)
                contentWidth = rowWidth;
        }
        var hasStatus = !string.IsNullOrWhiteSpace(state.Status);
        NFloat panelWidth = contentWidth + pad * 2;
        if (panelWidth < pad * 2 + (NFloat)Px(88))
            panelWidth = pad * 2 + (NFloat)Px(88);
        if (panelWidth > safe.Width)
            panelWidth = safe.Width;
        NFloat text = hasStatus ? line + gap : 0;
        NFloat buttonsBlock = rows.Count * buttonHeight + Math.Max(0, rows.Count - 1) * gap;
        NFloat panelHeight = pad + text + buttonsBlock + pad;
        if (panelHeight > safe.Height)
            panelHeight = safe.Height;
        var home = panelWidth <= safe.Width && panelHeight <= safe.Height ? safe : window;
        NFloat panelX = picture.X + (picture.Width - panelWidth) / 2;
        NFloat panelY = picture.Y + (picture.Height - panelHeight) / 2;
        if (panelX < home.X)
            panelX = home.X;
        if (panelY < home.Y)
            panelY = home.Y;
        if (panelX + panelWidth > home.X + home.Width)
            panelX = home.X + home.Width - panelWidth;
        if (panelY + panelHeight > home.Y + home.Height)
            panelY = home.Y + home.Height - panelHeight;
        AppKit.SetFrame(_panel.Handle, new CGRect(panelX, panelY, panelWidth, panelHeight));
        // The panel is not flipped: y grows upward, so the status sits at the top.
        NFloat top = panelHeight - pad;
        var inner = panelWidth - pad * 2;
        if (hasStatus)
        {
            PlaceLine(_status, pad, top - line, inner, line);
            top -= line + gap;
        }
        else if (_status is not null)
        {
            AppKit.SetFrame(_status.Handle, new CGRect(0, 0, 1, 1));
        }
        foreach (var lineRow in rows)
        {
            top -= buttonHeight;
            NFloat rowWidth = 0;
            foreach (var index in lineRow)
                rowWidth += widths[index];
            if (lineRow.Count > 1)
                rowWidth += gap * (lineRow.Count - 1);
            NFloat x = pad;
            if (rowWidth < inner)
                x = pad + (inner - rowWidth) / 2;
            foreach (var index in lineRow)
            {
                AppKit.SetFrame(_buttons[index].Handle, new CGRect(x, top, widths[index], buttonHeight));
                x += widths[index] + gap;
            }
            top -= gap;
        }
        for (var i = shown; i < _buttons.Count; i++)
            AppKit.SetFrame(_buttons[i].Handle, new CGRect(0, 0, 1, 1));
    }

    // UIKit points mapped into an AppKit view, the same scale the hosted
    // picture uses. Failure leaves the caller on its own fallback.
    static bool TryPlayRect(UIView? play, NativeHandle space, out CGRect area)
    {
        area = new CGRect(0, 0, 0, 0);
        var spaceBounds = AppKit.Bounds(space);
        if (play?.Window is not UIWindow window)
            return false;
        double scale = 1;
        if (window.Bounds.Width > 1 && spaceBounds.Width > 1)
            scale = (double)spaceBounds.Width / (double)window.Bounds.Width;
        if (scale < 0.2 || scale > 5 || double.IsNaN(scale) || double.IsInfinity(scale))
            scale = 1;
        CGRect inWindow;
        try
        {
            inWindow = play.ConvertRectToView(play.Bounds, window);
        }
        catch (Exception)
        {
            return false;
        }
        var width = (double)inWindow.Width * scale;
        var height = (double)inWindow.Height * scale;
        if (width < 2 || height < 2)
            return false;
        var x = (double)inWindow.X * scale;
        var flipped = AppKit.Flag(space, "isFlipped");
        var y = flipped
            ? (double)inWindow.Y * scale
            : (double)spaceBounds.Height - ((double)inWindow.Y * scale) - height;
        var mapped = new CGRect((NFloat)x, (NFloat)y, (NFloat)width, (NFloat)height);
        var clipped = Intersect(mapped, spaceBounds);
        if (clipped.Width < 2 || clipped.Height < 2)
            return false;
        if (Math.Abs((double)clipped.X - (double)spaceBounds.X) < 4 &&
            Math.Abs((double)clipped.Y - (double)spaceBounds.Y) < 4 &&
            Math.Abs((double)clipped.Width - (double)spaceBounds.Width) < 8 &&
            Math.Abs((double)clipped.Height - (double)spaceBounds.Height) < 8)
            clipped = spaceBounds;
        area = clipped;
        return true;
    }

    double Px(double design) => Chrome.AppKit(design);

    static string OneLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";
        return text.Replace('\r', ' ').Replace('\n', ' ').Trim();
    }

    static CGRect Inset(CGRect rect, NFloat margin)
    {
        var width = (double)rect.Width - (double)margin * 2;
        var height = (double)rect.Height - (double)margin * 2;
        if (width < 1 || height < 1)
            return rect;
        return new CGRect(rect.X + margin, rect.Y + margin, (NFloat)width, (NFloat)height);
    }

    static CGRect Intersect(CGRect a, CGRect b)
    {
        var x1 = Math.Max((double)a.X, (double)b.X);
        var y1 = Math.Max((double)a.Y, (double)b.Y);
        var x2 = Math.Min((double)a.X + (double)a.Width, (double)b.X + (double)b.Width);
        var y2 = Math.Min((double)a.Y + (double)a.Height, (double)b.Y + (double)b.Height);
        if (x2 <= x1 || y2 <= y1)
            return new CGRect(0, 0, 0, 0);
        return new CGRect((NFloat)x1, (NFloat)y1, (NFloat)(x2 - x1), (NFloat)(y2 - y1));
    }

    static void PlaceLine(NSObject? field, NFloat x, NFloat y, NFloat width, NFloat height)
    {
        if (field is null)
            return;
        AppKit.SetFrame(field.Handle, new CGRect(x, y, width, height));
    }

    NSObject? Label()
    {
        if (_panel is null)
            return null;
        var created = AppKit.Label(" ");
        if (created == NativeHandle.Zero)
            return null;
        var field = Runtime.GetNSObject<NSObject>(created);
        if (field is null)
            return null;
        AppKit.SendBool(field.Handle, "setBezeled:", false);
        AppKit.SendBool(field.Handle, "setDrawsBackground:", false);
        AppKit.SendBool(field.Handle, "setEditable:", false);
        AppKit.SendBool(field.Handle, "setSelectable:", false);
        AppKit.SendBool(field.Handle, "setBordered:", false);
        AppKit.SendUInt(field.Handle, "setAlignment:", 1);
        var font = AppKit.Font((NFloat)Px(16), 0);
        AppKit.Send(field.Handle, "setFont:", font);
        var ink = AppKit.Color(0.95f, 0.95f, 0.95f, 1f);
        AppKit.Send(field.Handle, "setTextColor:", ink);
        AppKit.AddAbove(_panel.Handle, field.Handle);
        return field;
    }

    NSObject? CreateButton(int index)
    {
        var title = Keep(" ");
        var handle = AppKit.CreateButton(
            Class.GetHandle("NSButton"),
            Selector.GetHandle("buttonWithTitle:target:action:"),
            title.Handle,
            _target.Handle,
            Selector.GetHandle("rhPlayOption:"));
        if (handle == IntPtr.Zero)
            return null;
        var button = Runtime.GetNSObject<NSObject>(handle);
        if (button is null)
            return null;
        AppKit.SendUInt(button.Handle, "setTag:", (ulong)index);
        return button;
    }

    void StyleButton(NativeHandle button, string title, bool primary, bool focused)
    {
        AppKit.SendBool(button, "setBordered:", false);
        AppKit.SendBool(button, "setWantsLayer:", true);
        SetTitle(button, title.Length == 0 ? " " : title);
        var font = AppKit.Font((NFloat)Px(17), 0);
        var ink = focused
            ? AppKit.Color(0.086f, 0.086f, 0.086f, 1f)
            : AppKit.Color(0.95f, 0.95f, 0.95f, 1f);
        var fontObject = Runtime.GetNSObject<NSObject>(font);
        var inkObject = Runtime.GetNSObject<NSObject>(ink);
        if (fontObject is not null && inkObject is not null)
        {
            using var fontKey = new NSString("NSFont");
            using var colorKey = new NSString("NSColor");
            using var caption = new NSAttributedString(title, new NSDictionary(
                fontObject, fontKey,
                inkObject, colorKey));
            AppKit.Send(button, "setAttributedTitle:", caption.Handle);
        }
        var layer = AppKit.Send(button, "layer");
        if (layer == NativeHandle.Zero)
            return;
        var fill = Runtime.GetNSObject<NSObject>(focused
            ? AppKit.Color(1f, 1f, 1f, 1f)
            : AppKit.Color(1f, 1f, 1f, 0.16f));
        var edge = Runtime.GetNSObject<NSObject>(focused
            ? AppKit.Color(1f, 1f, 1f, 1f)
            : primary
                ? AppKit.Color(1f, 1f, 1f, 0.9f)
                : AppKit.Color(1f, 1f, 1f, 0.45f));
        if (fill is null || edge is null)
            return;
        AppKit.Send(layer, "setBackgroundColor:", AppKit.Send(fill.Handle, "CGColor"));
        AppKit.Send(layer, "setBorderColor:", AppKit.Send(edge.Handle, "CGColor"));
        AppKit.SendFloat(layer, "setCornerRadius:", 0);
        AppKit.SendFloat(layer, "setBorderWidth:", (NFloat)Math.Max(1, Px(1)));
        AppKit.SendBool(layer, "setOpaque:", false);
        AppKit.SendBool(layer, "setMasksToBounds:", true);
    }

    void StylePanel(NativeHandle panel)
    {
        AppKit.SendBool(panel, "setWantsLayer:", true);
        var layer = AppKit.Send(panel, "layer");
        if (layer == NativeHandle.Zero)
            return;
        // Keep the colors alive across the CGColor hand-off. An unretained
        // calibrated color can vanish before the layer copies it, and the
        // plate stays clear.
        var fill = Runtime.GetNSObject<NSObject>(AppKit.Color(0.05f, 0.05f, 0.05f, 0.72f));
        var edge = Runtime.GetNSObject<NSObject>(AppKit.Color(1f, 1f, 1f, 0.45f));
        if (fill is null || edge is null)
            return;
        AppKit.Send(layer, "setBackgroundColor:", AppKit.Send(fill.Handle, "CGColor"));
        AppKit.Send(layer, "setBorderColor:", AppKit.Send(edge.Handle, "CGColor"));
        AppKit.SendFloat(layer, "setCornerRadius:", 0);
        AppKit.SendFloat(layer, "setBorderWidth:", (NFloat)Math.Max(1, Px(1)));
        AppKit.SendBool(layer, "setOpaque:", false);
        AppKit.SendBool(layer, "setMasksToBounds:", true);
    }

    static void SetText(NSObject? field, string text)
    {
        if (field is null)
            return;
        using var value = new NSString(text);
        AppKit.Send(field.Handle, "setStringValue:", value.Handle);
    }

    static void SetTitle(NativeHandle button, string text)
    {
        using var value = new NSString(text);
        AppKit.Send(button, "setTitle:", value.Handle);
    }

    NSString Keep(string text)
    {
        var value = new NSString(text);
        _held.Add(value);
        return value;
    }

    NativeHandle ContentView()
    {
        var window = HostWindow();
        if (window == NativeHandle.Zero)
            return NativeHandle.Zero;
        return AppKit.Send(window, "contentView");
    }

    NativeHandle HostWindow()
    {
        if (_host is null)
            return NativeHandle.Zero;
        var uiWindow = AppKit.SendIf(_host.Handle, "window");
        string[] outer = ["_nsWindow", "nsWindow", "attachedWindow", "_attachedWindow", "_hostWindow", "hostWindow"];
        string[] inner = ["attachedWindow", "_attachedWindow", "nsWindow", "_nsWindow", "window"];
        var roots = new List<NativeHandle>();
        if (uiWindow != NativeHandle.Zero)
            roots.Add(uiWindow);
        foreach (var name in outer)
        {
            var value = AppKit.SendIf(uiWindow, name);
            if (value != NativeHandle.Zero)
                roots.Add(value);
        }
        foreach (var root in roots)
        {
            if (AppKit.IsWindow(root))
                return root;
            foreach (var name in inner)
            {
                var value = AppKit.SendIf(root, name);
                if (value != NativeHandle.Zero && AppKit.IsWindow(value))
                    return value;
            }
        }
        var app = AppKit.SharedApp();
        var key = AppKit.Send(app, "keyWindow");
        if (key != NativeHandle.Zero)
            return key;
        var main = AppKit.Send(app, "mainWindow");
        if (main != NativeHandle.Zero)
            return main;
        return AppKit.Send(AppKit.Send(app, "windows"), "firstObject");
    }

    static bool Near(CGRect a, CGRect b) =>
        Math.Abs((double)a.X - (double)b.X) < 0.5 &&
        Math.Abs((double)a.Y - (double)b.Y) < 0.5 &&
        Math.Abs((double)a.Width - (double)b.Width) < 0.5 &&
        Math.Abs((double)a.Height - (double)b.Height) < 0.5;

    [Register("RhPlayOptionsTarget")]
    sealed class OptionsTarget : NSObject
    {
        public Action<int>? Clicked;

        [Export("rhPlayOption:")]
        void RhPlayOption(NSObject sender)
        {
            var tag = AppKit.Count(sender.Handle, "tag");
            Clicked?.Invoke((int)tag);
        }
    }

    static class AppKit
    {
        static readonly HandleSend Send0 = Bind<HandleSend>("NativeHandle_objc_msgSend");
        static readonly HandleSend1 Send1 = Bind<HandleSend1>("NativeHandle_objc_msgSend_NativeHandle");
        static readonly HandleSendUInt SendUInt1 = Bind<HandleSendUInt>("NativeHandle_objc_msgSend_UIntPtr");
        static readonly HandleSendRect SendRect1 = Bind<HandleSendRect>("NativeHandle_objc_msgSend_CGRect");
        static readonly BoolSend SendBool0 = Bind<BoolSend>("bool_objc_msgSend");
        static readonly BoolSend1 SendBool1 = Bind<BoolSend1>("bool_objc_msgSend_NativeHandle");
        static readonly VoidSend SendVoid0 = Bind<VoidSend>("void_objc_msgSend");
        static readonly VoidSendBool SendBoolVoid = Bind<VoidSendBool>("void_objc_msgSend_bool");
        static readonly VoidSendNFloat SendNFloat = Bind<VoidSendNFloat>("void_objc_msgSend_nfloat");
        static readonly VoidSendUInt SendUIntVoid = Bind<VoidSendUInt>("void_objc_msgSend_UIntPtr");
        static readonly RectSend SendRect = Bind<RectSend>("CGRect_objc_msgSend");
        static readonly VoidSendRect SendRectVoid = Bind<VoidSendRect>("void_objc_msgSend_CGRect");
        static readonly UIntPtrSend SendUInt0 = Bind<UIntPtrSend>("UIntPtr_objc_msgSend");
        static readonly HandleSend2NFloat Send2Float = Bind<HandleSend2NFloat>("NativeHandle_objc_msgSend_nfloat_nfloat");
        static readonly HandleSend4NFloat Send4Float = Bind<HandleSend4NFloat>("NativeHandle_objc_msgSend_nfloat_nfloat_nfloat_nfloat");
        static readonly VoidSendOrder SendOrder = Bind<VoidSendOrder>("void_objc_msgSend_NativeHandle_IntPtr_NativeHandle");
        static readonly IntPtrSend3 Send3 = Bind<IntPtrSend3>("IntPtr_objc_msgSend_IntPtr_IntPtr_IntPtr");
        static readonly RectSendView SendRectView = Bind<RectSendView>("CGRect_objc_msgSend_CGRect_NativeHandle");

        public static NativeHandle SharedApp() => Send(Class.GetHandle("NSApplication"), "sharedApplication");

        public static NativeHandle Send(NativeHandle receiver, string selector) =>
            Send0(receiver, Selector.GetHandle(selector));

        public static NativeHandle Send(NativeHandle receiver, string selector, NativeHandle arg) =>
            Send1(receiver, Selector.GetHandle(selector), arg);

        public static NativeHandle SendIf(NativeHandle receiver, string selector)
        {
            if (receiver == NativeHandle.Zero || !Responds(receiver, selector))
                return NativeHandle.Zero;
            return Send(receiver, selector);
        }

        public static bool Responds(NativeHandle receiver, string selector) =>
            SendBool1(receiver, Selector.GetHandle("respondsToSelector:"), Selector.GetHandle(selector));

        public static bool Flag(NativeHandle receiver, string selector) =>
            SendBool0(receiver, Selector.GetHandle(selector));

        public static void SendVoid(NativeHandle receiver, string selector) =>
            SendVoid0(receiver, Selector.GetHandle(selector));

        public static void SendBool(NativeHandle receiver, string selector, bool value) =>
            SendBoolVoid(receiver, Selector.GetHandle(selector), value);

        public static void SendFloat(NativeHandle receiver, string selector, NFloat value) =>
            SendNFloat(receiver, Selector.GetHandle(selector), value);

        public static void SendUInt(NativeHandle receiver, string selector, ulong value) =>
            SendUIntVoid(receiver, Selector.GetHandle(selector), (UIntPtr)value);

        public static CGRect Bounds(NativeHandle receiver) =>
            SendRect(receiver, Selector.GetHandle("bounds"));

        public static CGRect Frame(NativeHandle receiver) =>
            SendRect(receiver, Selector.GetHandle("frame"));

        public static void SetFrame(NativeHandle receiver, CGRect frame) =>
            SendRectVoid(receiver, Selector.GetHandle("setFrame:"), frame);

        public static ulong Count(NativeHandle receiver) =>
            (ulong)SendUInt0(receiver, Selector.GetHandle("count"));

        public static ulong Count(NativeHandle receiver, string selector) =>
            (ulong)SendUInt0(receiver, Selector.GetHandle(selector));

        public static NativeHandle At(NativeHandle array, long index) =>
            SendUInt1(array, Selector.GetHandle("objectAtIndex:"), (UIntPtr)index);

        public static bool IsWindow(NativeHandle receiver) =>
            SendBool1(receiver, Selector.GetHandle("isKindOfClass:"), Class.GetHandle("NSWindow"));

        public static NativeHandle Font(NFloat size, NFloat weight) =>
            Send2Float(Class.GetHandle("NSFont"), Selector.GetHandle("systemFontOfSize:weight:"), size, weight);

        public static NativeHandle Color(NFloat red, NFloat green, NFloat blue, NFloat alpha) =>
            Send4Float(
                Class.GetHandle("NSColor"),
                Selector.GetHandle("colorWithCalibratedRed:green:blue:alpha:"),
                red, green, blue, alpha);

        public static void AddAbove(NativeHandle parent, NativeHandle child) =>
            AddAbove(parent, child, NativeHandle.Zero);

        public static void AddAbove(NativeHandle parent, NativeHandle child, NativeHandle relative) =>
            SendOrder(parent, Selector.GetHandle("addSubview:positioned:relativeTo:"), child, (IntPtr)1, relative);

        public static bool SameText(NativeHandle text, string value)
        {
            if (text == NativeHandle.Zero)
                return false;
            using var name = new NSString(value);
            return SendBool1(text, Selector.GetHandle("isEqualToString:"), name.Handle);
        }

        public static CGRect Convert(NativeHandle view, CGRect rect, NativeHandle toView) =>
            SendRectView(view, Selector.GetHandle("convertRect:toView:"), rect, toView);

        public static bool IsMarked(NativeHandle view, string marker)
        {
            var ident = SendIf(view, "accessibilityIdentifier");
            if (ident == NativeHandle.Zero)
                return false;
            using var name = new NSString(marker);
            return SendBool1(ident, Selector.GetHandle("isEqualToString:"), name.Handle);
        }

        public static IntPtr CreateButton(NativeHandle cls, NativeHandle selector, NativeHandle title, NativeHandle target, NativeHandle action) =>
            Send3(cls, selector, title, target, action);

        public static NativeHandle CreateView(CGRect frame)
        {
            var alloc = Send(Class.GetHandle("NSView"), "alloc");
            if (alloc == NativeHandle.Zero)
                return NativeHandle.Zero;
            return SendRect1(alloc, Selector.GetHandle("initWithFrame:"), frame);
        }

        public static NativeHandle Label(string text)
        {
            using var value = new NSString(text);
            return Send(Class.GetHandle("NSTextField"), "labelWithString:", value.Handle);
        }

        static T Bind<T>(string name) where T : Delegate
        {
            const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            var wanted = typeof(T).GetMethod("Invoke")!.GetParameters().Length;
            var messaging = typeof(NSObject).Assembly.GetType("ObjCRuntime.Messaging")
                ?? throw new MissingMethodException("ObjCRuntime.Messaging");
            var method = messaging.GetMethods(flags).Single(candidate =>
                candidate.Name == name && candidate.GetParameters().Length == wanted);
            return method.CreateDelegate<T>();
        }

        delegate NativeHandle HandleSend(NativeHandle receiver, NativeHandle selector);
        delegate NativeHandle HandleSend1(NativeHandle receiver, NativeHandle selector, NativeHandle arg);
        delegate NativeHandle HandleSendUInt(NativeHandle receiver, NativeHandle selector, UIntPtr arg);
        delegate NativeHandle HandleSendRect(NativeHandle receiver, NativeHandle selector, CGRect arg);
        delegate bool BoolSend(NativeHandle receiver, NativeHandle selector);
        delegate bool BoolSend1(NativeHandle receiver, NativeHandle selector, NativeHandle arg);
        delegate void VoidSend(NativeHandle receiver, NativeHandle selector);
        delegate void VoidSendBool(NativeHandle receiver, NativeHandle selector, bool arg);
        delegate void VoidSendNFloat(NativeHandle receiver, NativeHandle selector, NFloat arg);
        delegate void VoidSendUInt(NativeHandle receiver, NativeHandle selector, UIntPtr arg);
        delegate CGRect RectSend(NativeHandle receiver, NativeHandle selector);
        delegate void VoidSendRect(NativeHandle receiver, NativeHandle selector, CGRect arg);
        delegate UIntPtr UIntPtrSend(NativeHandle receiver, NativeHandle selector);
        delegate NativeHandle HandleSend2NFloat(NativeHandle receiver, NativeHandle selector, NFloat a, NFloat b);
        delegate NativeHandle HandleSend4NFloat(NativeHandle receiver, NativeHandle selector, NFloat a, NFloat b, NFloat c, NFloat d);
        delegate void VoidSendOrder(NativeHandle receiver, NativeHandle selector, NativeHandle child, IntPtr position, NativeHandle relative);
        delegate IntPtr IntPtrSend3(IntPtr receiver, IntPtr selector, IntPtr title, IntPtr target, IntPtr action);
        delegate CGRect RectSendView(NativeHandle receiver, NativeHandle selector, CGRect rect, NativeHandle view);
    }
}
