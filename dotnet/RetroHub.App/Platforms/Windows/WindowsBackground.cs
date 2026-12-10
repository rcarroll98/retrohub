using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using RetroHub.Sync;

namespace RetroHub.App;

internal sealed class WindowsBackground
{
    const uint CallbackMessage = 0x8051;
    readonly Window _window;
    readonly AppState _state;
    readonly Microsoft.UI.Xaml.Window _native;
    readonly nint _hwnd;
    readonly SubclassProc _callback;
    readonly uint _taskbarCreated;
    nint _icon;
    bool _ownedIcon, _trayReady, _exiting, _hiding;
    static WindowsBackground? _current;

    public static void Attach(Window window, AppState state)
    {
        window.Created += (_, _) =>
        {
            if (_current is null && window.Handler?.PlatformView is Microsoft.UI.Xaml.Window native)
                _current = new WindowsBackground(window, state, native);
        };
    }
    WindowsBackground(Window window, AppState state, Microsoft.UI.Xaml.Window native)
    {
        _window=window; _state=state; _native=native;
        _hwnd=WinRT.Interop.WindowNative.GetWindowHandle(native);
        var iconPath = Path.Combine(AppContext.BaseDirectory, "appicon.ico");
        if (File.Exists(iconPath)) native.AppWindow.SetIcon(iconPath);
        _callback=WindowProc; _taskbarCreated=RegisterWindowMessage("TaskbarCreated");
        if (!SetWindowSubclass(_hwnd,_callback,51,0)) return;
        _icon=LoadImage(0,iconPath,1,16,16,0x10);
        _ownedIcon=_icon!=0; if (_icon==0) _icon=LoadIcon(0,32512);
        AddIcon();
        native.AppWindow.Closing += OnClosing;
        window.Destroying += (_, _) => Cleanup();
        state.LibraryChanged += UpdateIcon;
        WindowsInstance.Attach(command => native.DispatcherQueue.TryEnqueue(() => { if(command=='X') _=QuitAsync(); else Show(); }));
        if (WindowsInstance.Background) native.DispatcherQueue.TryEnqueue(() => _=HideAsync());
        else window.Activated += EnterInitialFullscreen;

        void EnterInitialFullscreen(object? sender, EventArgs args)
        {
            window.Activated -= EnterInitialFullscreen;
            native.DispatcherQueue.TryEnqueue(() => native.AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen));
        }
    }
    internal static bool IsForeground => _current is { } host && GetForegroundWindow() == host._hwnd;

    internal static void ToggleFullscreen()
    {
        if (_current is not { } host) return;
        var appWindow = host._native.AppWindow;
        appWindow.SetPresenter(appWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen
            ? AppWindowPresenterKind.Default
            : AppWindowPresenterKind.FullScreen);
    }

    [DllImport("user32.dll")]
    static extern nint GetForegroundWindow();

    void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_exiting) return;
        args.Cancel=true; _=HideAsync();
    }
    async Task HideAsync()
    {
        if (_hiding || !_trayReady || _exiting) return;
        _hiding=true;
        try
        {
            if (_window.Page is NavigationPage { CurrentPage: EmulatorPage game } && game.IsRunning)
                await game.StopForWindowCloseAsync();
            if (!_exiting) { GameControllerInput.SetBackground(true); _native.AppWindow.Hide(); }
        }
        finally { _hiding=false; }
    }
    void Show()
    {
        GameControllerInput.SetBackground(false);
        _native.AppWindow.Show();
        ShowWindow(_hwnd, 9);
        _native.AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        _native.Activate();
        SetForegroundWindow(_hwnd);
    }
    async Task QuitAsync()
    {
        if (_exiting) return;
        _exiting=true;
        try
        {
            if (_window.Page is NavigationPage { CurrentPage: EmulatorPage game } && game.IsRunning)
                await game.StopForWindowCloseAsync();
            await _state.ShutdownAsync();
        }
        finally { Cleanup(); WindowsInstance.Close(); Application.Current?.Quit(); Environment.Exit(0); }
    }
    async Task SyncAsync()
    {
        try { await _state.EnsureAsync(); await _state.SyncAllAsync(); }
        catch (Exception) { /* The status remains available when the window is opened. */ }
        UpdateIcon();
    }
    void Menu()
    {
        nint menu=CreatePopupMenu();
        try
        {
            AppendMenu(menu,0,1,"Open RetroHub"); AppendMenu(menu,0,2,"Sync now");
            AppendMenu(menu,WindowsStartup.Enabled?8u:0u,3,"Start with Windows");
            AppendMenu(menu,0x800,0,""); AppendMenu(menu,0,4,"Exit RetroHub");
            GetCursorPos(out var point); SetForegroundWindow(_hwnd);
            uint selected=TrackPopupMenu(menu,0x102,point.X,point.Y,0,_hwnd,0); PostMessage(_hwnd,0,0,0);
            switch(selected)
            {
                case 1: Show(); break;
                case 2: _=SyncAsync(); break;
                case 3: try { WindowsStartup.SetEnabled(!WindowsStartup.Enabled); } catch(Exception) { Show(); } break;
                case 4: _=QuitAsync(); break;
            }
        }
        finally { DestroyMenu(menu); }
    }
    nint WindowProc(nint hwnd,uint message,nuint wparam,nint lparam,nuint id,nuint data)
    {
        if(message==CallbackMessage)
        {
            uint action=(uint)(lparam.ToInt64()&0xffff);
            if(action is 0x205 or 0x7b) Menu();
            else if(action is 0x202 or 0x203 or 0x400 or 0x401) Show();
            return 0;
        }
        if(message==_taskbarCreated) AddIcon();
        if(message==0x11) _exiting=true; // Let Windows sign-out/shutdown close the window.
        return DefSubclassProc(hwnd,message,wparam,lparam);
    }
    NotifyData IconData() => new() { Size=(uint)Marshal.SizeOf<NotifyData>(),Hwnd=_hwnd,Id=1,Flags=7,
        Callback=CallbackMessage,Icon=_icon,Tip="RetroHub · "+PeerConnectionStatus.Summary(_state.Catalog?.ListPeers()??[]),Info="",InfoTitle="" };
    void AddIcon()
    {
        if(_exiting) return;
        var icon=IconData(); _trayReady=ShellNotifyIcon(0,ref icon);
        if(_trayReady) { icon.Version=4; ShellNotifyIcon(4,ref icon); }
    }
    void UpdateIcon() => _native.DispatcherQueue.TryEnqueue(() => { if(_trayReady && !_exiting) {var data=IconData(); if(data.Tip.Length>127) data.Tip=data.Tip[..127]; ShellNotifyIcon(1,ref data);} });
    void Cleanup()
    {
        _state.LibraryChanged-=UpdateIcon;
        if(_trayReady) {var data=new NotifyData {Size=(uint)Marshal.SizeOf<NotifyData>(),Hwnd=_hwnd,Id=1,Tip="",Info="",InfoTitle=""}; ShellNotifyIcon(2,ref data); _trayReady=false;}
        RemoveWindowSubclass(_hwnd,_callback,51);
        if(_ownedIcon && _icon!=0) {DestroyIcon(_icon); _icon=0;}
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct NotifyData
    {
        public uint Size; public nint Hwnd; public uint Id,Flags,Callback; public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string Tip;
        public uint State,StateMask;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=64)] public string InfoTitle;
        public uint InfoFlags; public Guid Guid; public nint BalloonIcon;
    }
    [StructLayout(LayoutKind.Sequential)] struct Point {public int X,Y;}
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate nint SubclassProc(nint hwnd,uint message,nuint wparam,nint lparam,nuint id,nuint data);
    [DllImport("comctl32.dll")] static extern bool SetWindowSubclass(nint hwnd,SubclassProc proc,nuint id,nuint data);
    [DllImport("comctl32.dll")] static extern bool RemoveWindowSubclass(nint hwnd,SubclassProc proc,nuint id);
    [DllImport("comctl32.dll")] static extern nint DefSubclassProc(nint hwnd,uint message,nuint wparam,nint lparam);
    [DllImport("shell32.dll",EntryPoint="Shell_NotifyIconW",CharSet=CharSet.Unicode)] static extern bool ShellNotifyIcon(uint action,ref NotifyData data);
    [DllImport("user32.dll",EntryPoint="LoadImageW",CharSet=CharSet.Unicode)] static extern nint LoadImage(nint instance,string name,uint type,int x,int y,uint flags);
    [DllImport("user32.dll",EntryPoint="LoadIconW")] static extern nint LoadIcon(nint instance,nint name);
    [DllImport("user32.dll")] static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll",EntryPoint="RegisterWindowMessageW",CharSet=CharSet.Unicode)] static extern uint RegisterWindowMessage(string message);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint hwnd,int command);
    [DllImport("user32.dll")] static extern nint CreatePopupMenu();
    [DllImport("user32.dll",EntryPoint="AppendMenuW",CharSet=CharSet.Unicode)] static extern bool AppendMenu(nint menu,uint flags,nuint id,string text);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] static extern uint TrackPopupMenu(nint menu,uint flags,int x,int y,int reserved,nint hwnd,nint rect);
    [DllImport("user32.dll")] static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll",EntryPoint="PostMessageW")] static extern bool PostMessage(nint hwnd,uint message,nuint wparam,nint lparam);
}
