using System.Runtime.InteropServices;
using Microsoft.Maui.Handlers;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Border = Microsoft.UI.Xaml.Controls.Border;
using Window = Microsoft.UI.Xaml.Window;

namespace RetroHub.App;

public class EmulatorViewHandler : ViewHandler<EmulatorView, Border>
{
    public static IPropertyMapper<EmulatorView, EmulatorViewHandler> Mapper { get; } =
        new PropertyMapper<EmulatorView, EmulatorViewHandler>(ViewMapper);

    private const string HostClass = "RetroHubPlayHost";
    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsClipSiblings = 0x04000000;
    private const int WsClipChildren = 0x02000000;
    private const int WsExNoActivate = 0x08000000;
    private const int WsExToolWindow = 0x00000080;
    private const int SwpNoActivate = 0x0010;
    private const int SwpShowWindow = 0x0040;
    private const int SwpHideWindow = 0x0080;
    private const int WmEraseBkgnd = 0x0014;
    private const int WmSize = 0x0005;

    private static readonly WndProcDelegate HostWndProcDelegate = HostWndProc;
    private static readonly Dictionary<nint, EmulatorViewHandler> Hosts = new();
    private static bool _classReady;

    private nint _child;
    private Border? _border;
    private Window? _window;
    private AppWindow? _appWindow;
    private bool _placed;
    private bool _placeShow;
    private int _placeX;
    private int _placeY;
    private int _placeW;
    private int _placeH;

    public EmulatorViewHandler() : base(Mapper)
    {
    }

    protected override Border CreatePlatformView() => new();

    protected override void ConnectHandler(Border platformView)
    {
        base.ConnectHandler(platformView);
        _border = platformView;
        platformView.Loaded += OnLoaded;
        platformView.SizeChanged += OnSizeChanged;
        platformView.LayoutUpdated += OnLayout;
        VirtualView.HostPresentingChanged += OnPresentingChanged;
    }

    protected override void DisconnectHandler(Border platformView)
    {
        platformView.Loaded -= OnLoaded;
        platformView.SizeChanged -= OnSizeChanged;
        platformView.LayoutUpdated -= OnLayout;
        VirtualView.HostPresentingChanged -= OnPresentingChanged;
        if (_window is not null)
            _window.Activated -= OnActivated;
        if (_appWindow is not null)
        {
            _appWindow.Changed -= OnAppWindowChanged;
            _appWindow = null;
        }
        if (_child != 0)
        {
            Hosts.Remove(_child);
            DestroyWindow(_child);
            _child = 0;
        }
        _border = null;
        _window = null;
        base.DisconnectHandler(platformView);
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => Attach();

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => Place();

    private void OnLayout(object? sender, object e) => Place();

    private void OnPresentingChanged(object? sender, EventArgs e) => Place();

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated)
        {
            if (_child != 0)
            {
                ShowWindow(_child, 0);
                _placeShow = false;
            }
            return;
        }
        Place();
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidPositionChange || args.DidSizeChange || args.DidVisibilityChange)
            Place();
    }

    private void Attach()
    {
        if (_child != 0 || VirtualView.Window?.Handler?.PlatformView is not Window window)
            return;
        _window = window;
        var owner = WinRT.Interop.WindowNative.GetWindowHandle(window);
        RegisterHostClass();
        window.Activated += OnActivated;
        // WinUI draws with a swap chain that covers child HWNDs. An owned popup
        // is a separate window, so a running core stays visible over the play view.
        // It stays hidden until the core is drawing. An empty STATIC window was
        // covering the status and the buttons with the default light background.
        _child = CreateWindowExW(
            WsExNoActivate | WsExToolWindow,
            HostClass,
            "",
            WsPopup | WsClipSiblings | WsClipChildren,
            0,
            0,
            100,
            100,
            owner,
            0,
            GetModuleHandleW(null),
            0);
        if (_child == 0)
            return;
        Hosts[_child] = this;
        _appWindow = window.AppWindow;
        _appWindow.Changed += OnAppWindowChanged;
        Place();
    }

    private void Place()
    {
        if (_child == 0 || _border is null || _window is null)
            return;
        var scale = _border.XamlRoot?.RasterizationScale ?? 1;
        if (scale < 1)
            scale = 1;
        var width = (int)Math.Round(Math.Max(0, _border.ActualWidth) * scale);
        var height = (int)Math.Round(Math.Max(0, _border.ActualHeight) * scale);
        var show = VirtualView.HostPresenting && width >= 2 && height >= 2 && _appWindow is not { IsVisible: false };
        if (width < 2 || height < 2)
        {
            ShowWindow(_child, 0);
            return;
        }
        var owner = WinRT.Interop.WindowNative.GetWindowHandle(_window);
        var point = _border.TransformToVisual(_window.Content).TransformPoint(new global::Windows.Foundation.Point(0, 0));
        var origin = new Point
        {
            X = (int)Math.Round(point.X * scale),
            Y = (int)Math.Round(point.Y * scale)
        };
        ClientToScreen(owner, ref origin);
        // Skip a same-size move. Dolphin's flip swap chain stays blank if the
        // popup is resized after it is created, and layout runs on every frame.
        if (!_placed || _placeShow != show || _placeX != origin.X || _placeY != origin.Y || _placeW != width || _placeH != height)
        {
            // HWND_TOPMOST while presenting. WinUI's swap chain is above ordinary owned popups.
            var flags = SwpNoActivate | (show ? SwpShowWindow : SwpHideWindow);
            SetWindowPos(_child, show ? -1 : -2, origin.X, origin.Y, width, height, flags);
            _placed = true;
            _placeShow = show;
            _placeX = origin.X;
            _placeY = origin.Y;
            _placeW = width;
            _placeH = height;
        }
        VirtualView.SetSurface(_child, width, height);
    }

    private static void RegisterHostClass()
    {
        if (_classReady)
            return;
        var brush = CreateSolidBrush(0);
        var cls = new WndClass
        {
            Style = 0x0001 | 0x0002 | 0x0020,
            WndProc = Marshal.GetFunctionPointerForDelegate(HostWndProcDelegate),
            Instance = GetModuleHandleW(null),
            Background = brush,
            ClassName = HostClass
        };
        var atom = RegisterClassW(ref cls);
        if (atom == 0 && Marshal.GetLastWin32Error() != 1410)
            return;
        _classReady = true;
    }

    private static nint HostWndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == WmEraseBkgnd)
            return 1;
        if (msg == WmSize && Hosts.TryGetValue(hwnd, out var handler))
            handler.VirtualView?.NotifyHostSize();
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClass
    {
        public int Style;
        public nint WndProc;
        public int ClassExtra;
        public int WindowExtra;
        public nint Instance;
        public nint Icon;
        public nint Cursor;
        public nint Background;
        public nint MenuName;
        public string ClassName;
    }

    private delegate nint WndProcDelegate(nint hwnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(int exStyle, string className, string windowName, int style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);

    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassW(ref WndClass cls);

    [DllImport("user32", SetLastError = true)]
    private static extern bool DestroyWindow(nint window);

    [DllImport("user32", SetLastError = true)]
    private static extern bool ClientToScreen(nint window, ref Point point);

    [DllImport("user32", SetLastError = true)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, int flags);

    [DllImport("user32")]
    private static extern bool ShowWindow(nint window, int command);

    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern nint DefWindowProcW(nint hwnd, uint msg, nint wParam, nint lParam);

    [DllImport("gdi32")]
    private static extern nint CreateSolidBrush(int color);

    [DllImport("kernel32", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string? moduleName);
}
