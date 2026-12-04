namespace RetroHub.App;

public class App : Application
{
    private readonly AppState _state;

    public App(AppState state)
    {
        _state = state;
        UserAppTheme = AppTheme.Dark;
        Chrome.Install(this);
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        Chrome.Configure();
        var window = new Window(new NavigationPage(new HomePage(_state))
        {
            BarBackgroundColor = Palette.Background,
            BarTextColor = Palette.Text
        });
        if (DeviceInfo.Idiom == DeviceIdiom.Desktop)
        {
            var width = Chrome.Fit(Chrome.Dp(1180), Math.Max(Chrome.UiKitWidth, Chrome.AppKitWidth));
            var height = Chrome.Fit(Chrome.Dp(800), Math.Max(Chrome.UiKitHeight, Chrome.AppKitHeight));
            window.Width = width;
            window.Height = height;
            window.MinimumWidth = Math.Min(Chrome.Dp(900), width);
            window.MinimumHeight = Math.Min(Chrome.Dp(640), height);
        }
        ControllerNavigation.Attach(window);
#if WINDOWS
        GameControllerInput.Start(window);
        WindowsBackground.Attach(window, _state);
#endif
        return window;
    }

    protected override void OnStart() => _ = StartSyncAsync();

    async Task StartSyncAsync()
    {
        try { await _state.EnsureAsync(); await _state.ScanLibraryAsync(); await _state.SyncAllAsync(); }
        catch (Exception) { /* The home screen reports initialization errors when opened. */ }
    }

    protected override void OnSleep()
    {
#if ANDROID
        _ = _state.PauseServingAsync();
#endif
    }

    protected override void OnResume()
    {
#if ANDROID
        _state.ResumeServing();
#endif
        _ = _state.SyncAllAsync();
    }
}
