using System.Reflection;
using System.Runtime.InteropServices;
using CoreGraphics;
using Foundation;
using Microsoft.Maui.Dispatching;
using ObjCRuntime;
using UIKit;

namespace RetroHub.App;

// The PS2 picture is an NSView added above the UIKit tree. A MAUI button under
// that view cannot be seen or clicked, so the visible Back chip is an NSButton
// on the AppKit content view, above the Metal host.
sealed class FullscreenBackOverlay : IDisposable
{
    const float MoveSlop = 1.25f;
    const long Above = 1;

    readonly BackTarget _target = new();
    readonly Action _onActivity;
    readonly Action _onClick;
    NSObject? _button;
    IDispatcherTimer? _timer;
    UIView? _host;
    CGPoint _last;
    bool _haveLast;
    bool _showing;
    bool _disposed;

    public FullscreenBackOverlay(Action onActivity, Action onClick)
    {
        _onActivity = onActivity;
        _onClick = onClick;
        _target.Clicked = () =>
        {
            if (!_disposed)
                _onClick();
        };
    }

    public void Attach(UIView host) => _host = host;

    public void SetWatching(bool watching, IDispatcher? dispatcher)
    {
        if (_disposed)
            return;
        if (!watching)
        {
            StopTimer();
            _haveLast = false;
            return;
        }
        if (_timer is not null || dispatcher is null)
            return;
        _haveLast = false;
        _timer = dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(80);
        _timer.IsRepeating = true;
        _timer.Tick += (_, _) => OnTick();
        _timer.Start();
    }

    public bool Present(bool visible)
    {
        if (_disposed || _host is null)
            return false;
        try
        {
            if (!visible)
            {
                Hide();
                return false;
            }
            return Show();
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
        StopTimer();
        Hide();
        _button?.Dispose();
        _button = null;
        _target.Clicked = null;
        _target.Dispose();
        _host = null;
    }

    void OnTick()
    {
        if (_disposed || _host is null)
            return;
        try
        {
            if (_showing)
                Raise();
            if (MovedInsideWindow())
                _onActivity();
        }
        catch (Exception)
        {
        }
    }

    bool Show()
    {
        var content = ContentView();
        if (content == NativeHandle.Zero)
            return false;
        if (_button is null)
        {
            var created = CreateButton();
            if (created is null)
                return false;
            _button = created;
            Style(_button.Handle);
        }
        Raise();
        Place(_button.Handle, content);
        AppKit.SendBool(_button.Handle, "setHidden:", false);
        _showing = true;
        return true;
    }

    void Hide()
    {
        _showing = false;
        if (_button is null)
            return;
        AppKit.SendVoid(_button.Handle, "removeFromSuperview");
    }

    void Raise()
    {
        if (_button is null)
            return;
        var content = ContentView();
        if (content == NativeHandle.Zero)
            return;
        AppKit.AddAbove(content, _button.Handle);
        Place(_button.Handle, content);
    }

    void Place(NativeHandle button, NativeHandle content)
    {
        var bounds = AppKit.Bounds(content);
        if (bounds.Width < 2 || bounds.Height < 2)
            return;
        NFloat width = (NFloat)Chrome.AppKit(124);
        NFloat height = (NFloat)Chrome.AppKit(44);
        NFloat margin = (NFloat)Chrome.AppKit(16);
        var flipped = AppKit.Flag(content, "isFlipped");
        NFloat x = bounds.X + margin;
        NFloat y = flipped ? bounds.Y + margin : bounds.Y + bounds.Height - margin - height;
        AppKit.SetFrame(button, new CGRect(x, y, width, height));
    }

    bool MovedInsideWindow()
    {
        var window = HostWindow();
        if (window == NativeHandle.Zero || !AppKit.Flag(AppKit.SharedApp(), "isActive"))
            return false;
        var frame = AppKit.Frame(window);
        var point = AppKit.MouseLocation();
        if (point.X < frame.X || point.Y < frame.Y || point.X >= frame.X + frame.Width || point.Y >= frame.Y + frame.Height)
        {
            _haveLast = false;
            return false;
        }
        var buttons = AppKit.PressedButtons();
        if (!_haveLast)
        {
            _last = point;
            _haveLast = true;
            return false;
        }
        var moved = Math.Abs(point.X - _last.X) >= MoveSlop || Math.Abs(point.Y - _last.Y) >= MoveSlop;
        if (moved)
            _last = point;
        if (moved)
            return true;
        return _showing && buttons != 0;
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

    NSObject? CreateButton()
    {
        var title = new NSString("Back");
        var handle = AppKit.CreateButton(
            Class.GetHandle("NSButton"),
            Selector.GetHandle("buttonWithTitle:target:action:"),
            title.Handle,
            _target.Handle,
            Selector.GetHandle("rhFullscreenBack:"));
        if (handle == IntPtr.Zero)
            return null;
        return Runtime.GetNSObject<NSObject>(handle);
    }

    static void Style(NativeHandle button)
    {
        AppKit.SendBool(button, "setBordered:", false);
        AppKit.SendBool(button, "setWantsLayer:", true);
        var font = AppKit.Font((NFloat)Chrome.AppKit(17), 0f);
        var ink = AppKit.Color(0.831f, 0.831f, 0.831f, 1f);
        var fontObject = Runtime.GetNSObject<NSObject>(font);
        var inkObject = Runtime.GetNSObject<NSObject>(ink);
        if (fontObject is not null && inkObject is not null)
        {
            using var caption = new NSAttributedString("Back", new NSDictionary(
                fontObject, new NSString("NSFont"),
                inkObject, new NSString("NSColor")));
            AppKit.Send(button, "setAttributedTitle:", caption.Handle);
        }
        var layer = AppKit.Send(button, "layer");
        if (layer == NativeHandle.Zero)
            return;
        var fill = AppKit.Color(0.086f, 0.086f, 0.086f, 1f);
        var edge = AppKit.Color(0.227f, 0.227f, 0.227f, 1f);
        AppKit.Send(layer, "setBackgroundColor:", AppKit.Send(fill, "CGColor"));
        AppKit.Send(layer, "setBorderColor:", AppKit.Send(edge, "CGColor"));
        AppKit.SendFloat(layer, "setCornerRadius:", 0);
        AppKit.SendFloat(layer, "setBorderWidth:", (NFloat)Math.Max(1, Chrome.AppKit(1)));
        AppKit.SendBool(layer, "setMasksToBounds:", true);
        using var identifier = new NSString("FullscreenBack");
        AppKit.Send(button, "setAccessibilityIdentifier:", identifier.Handle);
        AppKit.Send(button, "setAccessibilityLabel:", identifier.Handle);
    }

    void StopTimer()
    {
        if (_timer is null)
            return;
        _timer.Stop();
        _timer = null;
    }

    [Register("RhFullscreenBackTarget")]
    sealed class BackTarget : NSObject
    {
        public Action? Clicked;

        [Export("rhFullscreenBack:")]
        void RhFullscreenBack(NSObject sender) => Clicked?.Invoke();
    }

    static class AppKit
    {
        static readonly HandleSend Send0 = Bind<HandleSend>("NativeHandle_objc_msgSend");
        static readonly HandleSend1 Send1 = Bind<HandleSend1>("NativeHandle_objc_msgSend_NativeHandle");
        static readonly BoolSend SendBool0 = Bind<BoolSend>("bool_objc_msgSend");
        static readonly BoolSend1 SendBool1 = Bind<BoolSend1>("bool_objc_msgSend_NativeHandle");
        static readonly VoidSend SendVoid0 = Bind<VoidSend>("void_objc_msgSend");
        static readonly VoidSendBool SendBoolVoid = Bind<VoidSendBool>("void_objc_msgSend_bool");
        static readonly VoidSendNFloat SendNFloat = Bind<VoidSendNFloat>("void_objc_msgSend_nfloat");
        static readonly RectSend SendRect = Bind<RectSend>("CGRect_objc_msgSend");
        static readonly VoidSendRect SendRectVoid = Bind<VoidSendRect>("void_objc_msgSend_CGRect");
        static readonly PointSend SendPoint = Bind<PointSend>("CGPoint_objc_msgSend");
        static readonly UIntPtrSend SendUInt = Bind<UIntPtrSend>("UIntPtr_objc_msgSend");
        static readonly HandleSend2NFloat Send2Float = Bind<HandleSend2NFloat>("NativeHandle_objc_msgSend_nfloat_nfloat");
        static readonly HandleSend4NFloat Send4Float = Bind<HandleSend4NFloat>("NativeHandle_objc_msgSend_nfloat_nfloat_nfloat_nfloat");
        static readonly VoidSendOrder SendOrder = Bind<VoidSendOrder>("void_objc_msgSend_NativeHandle_IntPtr_NativeHandle");
        static readonly IntPtrSend3 Send3 = Bind<IntPtrSend3>("IntPtr_objc_msgSend_IntPtr_IntPtr_IntPtr");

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

        public static CGRect Bounds(NativeHandle receiver) =>
            SendRect(receiver, Selector.GetHandle("bounds"));

        public static CGRect Frame(NativeHandle receiver) =>
            SendRect(receiver, Selector.GetHandle("frame"));

        public static void SetFrame(NativeHandle receiver, CGRect frame) =>
            SendRectVoid(receiver, Selector.GetHandle("setFrame:"), frame);

        public static CGPoint MouseLocation() =>
            SendPoint(Class.GetHandle("NSEvent"), Selector.GetHandle("mouseLocation"));

        public static ulong PressedButtons() =>
            (ulong)SendUInt(Class.GetHandle("NSEvent"), Selector.GetHandle("pressedMouseButtons"));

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
            SendOrder(parent, Selector.GetHandle("addSubview:positioned:relativeTo:"), child, (IntPtr)Above, NativeHandle.Zero);

        public static IntPtr CreateButton(NativeHandle cls, NativeHandle selector, NativeHandle title, NativeHandle target, NativeHandle action) =>
            Send3(cls, selector, title, target, action);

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
        delegate bool BoolSend(NativeHandle receiver, NativeHandle selector);
        delegate bool BoolSend1(NativeHandle receiver, NativeHandle selector, NativeHandle arg);
        delegate void VoidSend(NativeHandle receiver, NativeHandle selector);
        delegate void VoidSendBool(NativeHandle receiver, NativeHandle selector, bool arg);
        delegate void VoidSendNFloat(NativeHandle receiver, NativeHandle selector, NFloat arg);
        delegate CGRect RectSend(NativeHandle receiver, NativeHandle selector);
        delegate void VoidSendRect(NativeHandle receiver, NativeHandle selector, CGRect arg);
        delegate CGPoint PointSend(NativeHandle receiver, NativeHandle selector);
        delegate UIntPtr UIntPtrSend(NativeHandle receiver, NativeHandle selector);
        delegate NativeHandle HandleSend2NFloat(NativeHandle receiver, NativeHandle selector, NFloat a, NFloat b);
        delegate NativeHandle HandleSend4NFloat(NativeHandle receiver, NativeHandle selector, NFloat a, NFloat b, NFloat c, NFloat d);
        delegate void VoidSendOrder(NativeHandle receiver, NativeHandle selector, NativeHandle child, IntPtr position, NativeHandle relative);
        delegate IntPtr IntPtrSend3(IntPtr receiver, IntPtr selector, IntPtr title, IntPtr target, IntPtr action);
    }
}
