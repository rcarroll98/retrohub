using Microsoft.Maui.Controls;

namespace RetroHub.App;

// One full-window boot for a cold start. Popping back to the library does not play it again.
static class BootSequence
{
    public const int PlayMilliseconds = 5000;
    public const int FadeMilliseconds = 650;
    public const int SkipFadeMilliseconds = 180;

    static int _used;
    static BootSplash? _live;

    public static bool IsRunning => _live is not null;
    public static bool IsPlaying => _live is { IsRevealing:false };

    public static BootSplash? CreateColdStart()
    {
#if WINDOWS
        if (WindowsInstance.Background) return null;
#endif
        if (Interlocked.Exchange(ref _used, 1) != 0)
            return null;
        var splash = new BootSplash();
        _live = splash;
        return splash;
    }

    public static bool TrySkip()
    {
        var live = _live;
        if (live is null)
            return false;
        live.Skip();
        return true;
    }

    public static void Release(BootSplash splash)
    {
        if (ReferenceEquals(_live, splash))
            _live = null;
    }
}

sealed class BootSplash : Grid
{
    internal bool IsRevealing => _ending;
    bool _running;
    bool _ending;
    bool _closed;
    bool _attached;
    bool _waitingForLibrary;
    readonly BootVideoView _scene=new() { BackgroundColor=Colors.Black };

    public event EventHandler? Dismissed;
    public event Action<uint>? TransitionStarting;
    public Func<CancellationToken,Task>? PrepareLibraryAsync {get;set;}

    public BootSplash()
    {
        AutomationId = "BootSplash";
        BackgroundColor = Colors.Black;
        HorizontalOptions = LayoutOptions.Fill;
        VerticalOptions = LayoutOptions.Fill;
        InputTransparent = false;
        ZIndex = 8;
        Children.Add(new Label
        {
            Text = "RetroHub",
            TextColor = Palette.Text,
            FontSize = Chrome.Dp(28),
            FontAttributes = FontAttributes.Bold,
            CharacterSpacing=1,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            HorizontalTextAlignment = TextAlignment.Center
        });
        Children.Add(_scene);
        _scene.Started+=()=>Console.WriteLine("RetroHub intro playback started");
        _scene.Finished+=()=>BeginFade(BootSequence.FadeMilliseconds);
        _scene.SkipRequested+=Skip;
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => Skip();
        GestureRecognizers.Add(tap);
        var pointer = new PointerGestureRecognizer();
        pointer.PointerPressed += (_, _) => Skip();
        GestureRecognizers.Add(pointer);
        Loaded += (_, _) => EnsureStarted();
    }

    public void EnsureStarted()
    {
        if (_running || _closed || _ending || Dispatcher is null)
            return;
        _running = true;
        var cap = BootSequence.PlayMilliseconds + BootSequence.FadeMilliseconds + 6000;
        Dispatcher.StartTimer(TimeSpan.FromMilliseconds(cap), () =>
        {
            Close();
            return false;
        });
        _=LoadSceneAsync();
        Console.WriteLine($"RetroHub boot animation start {BootSequence.PlayMilliseconds}ms chrome {Chrome.Scale:0.00}");
    }

    async Task LoadSceneAsync()
    {
        try
        {
#if WINDOWS
            const string video="boot-particles-4k.mp4";
#else
            const string video="boot-particles.mp4";
#endif
            string path=Path.Combine(FileSystem.CacheDirectory,video);
            await using(var input=await FileSystem.OpenAppPackageFileAsync("recent-media/"+video))
            await using(var output=File.Create(path)) await input.CopyToAsync(output);
            if(_closed||_ending)return;
            _scene.FilePath=path;
        }
        catch(Exception){BeginFade(BootSequence.FadeMilliseconds);}
    }

    public void Skip()
    {
        if (_closed || _ending)
            return;
        Console.WriteLine("RetroHub boot animation skipped");
        BeginFade(BootSequence.SkipFadeMilliseconds);
    }

    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();
        if (Handler is not null)
        {
            _attached = true;
            EnsureStarted();
            return;
        }
        if (_attached && !_closed)
            Close();
    }

    void BeginFade(int milliseconds)
    {
        if (_closed || _ending)
            return;
        _ending = true;
        _scene.HoldFrame=true;
        TransitionStarting?.Invoke((uint)milliseconds);
        _ = FadeAsync((uint)milliseconds);
        _ = PrepareLibraryAfterIntroAsync();
    }

    async Task PrepareLibraryAfterIntroAsync()
    {
        if(_closed||_waitingForLibrary)return;
        _waitingForLibrary=true;
        // Images warm in background during the movie. Initialize WebGL only
        // after the moving particles finish; the row owns its loading indicator.
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try{if(PrepareLibraryAsync is {} prepare)await prepare(timeout.Token);}
        catch(OperationCanceledException){}
        catch(Exception e){Console.WriteLine($"Boot library preparation: {e.Message}");}
    }

    async Task FadeAsync(uint length)
    {
        try
        {
            await this.FadeToAsync(0, length, Easing.CubicInOut);
        }
        catch (Exception)
        {
            Opacity = 0;
        }
        Close();
    }

    void Close()
    {
        if (_closed)
            return;
        _closed = true;
        _=DisposeSceneAsync();
        BootSequence.Release(this);
        try
        {
            Dismissed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception)
        {
        }
        try
        {
            if (Parent is Layout layout)
                layout.Remove(this);
        }
        catch (Exception)
        {
        }
        Console.WriteLine("RetroHub boot animation end");
        ControllerNavigation.CompleteBoot();
    }
    Task DisposeSceneAsync(){try{_scene.Handler?.DisconnectHandler();}catch(Exception){}return Task.CompletedTask;}
}
