using System.Runtime.InteropServices;
using RetroHub.Sync;

namespace RetroHub.App;

public class EmulatorPage : ContentPage
{
#if WINDOWS
    private Xbox360Player? _xbox360Player;
#endif
#if ANDROID
    private Android.Content.PM.ScreenOrientation? _orientationBeforeWiiU;
    private Color? _navigationBackgroundBeforeWiiU;
    private NavigationPage? _wiiuFullscreenNavigation;
#endif
    private readonly AppState _state;
    private readonly LibraryEntry _game;
    private readonly EmulatorEngine _engine;
    private string? _xboxGamePath;
    private bool _xboxStarted;
    private readonly LibrarySystem? _biosSystem;
    private readonly EmulatorView _surface = new()
    {
        BackgroundColor = Colors.Black,
        HorizontalOptions = LayoutOptions.Fill,
        VerticalOptions = LayoutOptions.Fill
    };
    private readonly Label _status = new() { TextColor = Palette.Text, FontSize = Chrome.Dp(16), HorizontalTextAlignment = TextAlignment.Start };
    private readonly VerticalStackLayout _playPanel = new()
    {
        Padding = Chrome.Thick(24, 20),
        Spacing = Chrome.Dp(12),
        BackgroundColor = Palette.Background,
        HorizontalOptions = LayoutOptions.Fill,
        VerticalOptions = LayoutOptions.Start,
        ZIndex = 2,
        IsVisible = false
    };
    private readonly List<Button> _playButtons = new();
    private ScrollView? _playScroll;
    private readonly List<PlayAction> _actions = new();
    private PlayAction? _fullscreenAction;
    private Button? _backButton;
    private IDispatcherTimer? _backTimer;
    private EmulatorSession? _session;
    private int _running;
    private int _finished;
    private Task? _finish;
    private int _sentWidth;
    private int _sentHeight;
    private nint _sentSurface;
    private int _leaving;
    private long _lastPointerMs;
    private bool _fullscreen;
    private bool _optionsOpen;
    private bool _resumeAfterSurfaceLoss;
    private bool _pageGone;
    private int _starting;
    private int _startOnce;
    private int _xboxPump;
    private Thread? _xboxThread;
    private int _optionFocus = -1;
    private bool _playable;
    private bool _havePointer;
    private double _pointerX;
    private double _pointerY;
    private SafeAreaEdges _safeAreaEdges;
    const long BackIdleMs = 2000;

    public bool SupportsFullscreen => _playable;
    public bool IsFullscreen => _fullscreen;
    public EmulatorEngine Engine => _engine;
    public bool IsRunning => _running == 1;
    private StateCapture? _stateCapture;
    private Task _stateWork = Task.CompletedTask;
    private Task<bool>? _ps2StartTask;
    private bool _graphicsBusy;
    private PlayAction[]? _graphicsReturnActions;
    private void SettingsMenu(bool advanced=false,int offset=0,string? section=null)
    {
        try
        {
            Pause();
            _graphicsReturnActions??=_actions.ToArray();_actions.Clear();
            var rows=EmulatorSettings.Schema(_engine).Where(r=>r.Advanced==advanced).ToArray();
            if(section is null)
            {
                foreach(string category in rows.Select(r=>r.Section).Distinct().Order())
                {var name=category;_actions.Add(new PlayAction(name,()=>SettingsMenu(advanced,0,name)));}
                _actions.Add(new PlayAction(advanced?"Standard settings":"Advanced options",()=>SettingsMenu(!advanced)));
            }
            else
            {
                var group=rows.Where(r=>r.Section==section).ToArray();
                foreach(var row in group.Skip(offset).Take(10))
                {
                    var setting=row;var value=EmulatorSettings.Effective(_state.Catalog!,_engine,_game.Id,setting);
                    _actions.Add(new PlayAction(setting.Label+" · "+setting.Display(value)+(setting.ReadOnly.Length>0?" · Managed":""),()=>_ = EditSetting(setting,advanced,offset,section)));
                }
                if(offset>0)_actions.Add(new PlayAction("Previous settings",()=>SettingsMenu(advanced,Math.Max(0,offset-10),section)));
                if(offset+10<group.Length)_actions.Add(new PlayAction("Next settings",()=>SettingsMenu(advanced,offset+10,section)));
                _actions.Add(new PlayAction("Back to categories",()=>SettingsMenu(advanced)));
            }
            _actions.Add(new PlayAction("Back to pause menu",BackFromGraphics));
            _status.Text=(advanced?"Advanced options":"Emulator settings")+" · This game · Changes apply on the next launch.";
            RebuildPlayButtons();
        }
        catch(Exception ex){_status.Text="Settings: "+ex.Message;BackFromGraphics();}
    }
    private Task EditSetting(EmulatorSetting setting,bool advanced,int offset,string section)
    {
        if(setting.ReadOnly.Length>0){_status.Text=setting.Label+" · "+setting.ReadOnly;return Task.CompletedTask;}
        var catalog=_state.Catalog!;var value=EmulatorSettings.Effective(catalog,_engine,_game.Id,setting);
        _actions.Clear();
        void Save(string? next)
        {
            try {EmulatorSettings.Save(catalog,_engine,_game.Id,setting,next);SettingsMenu(advanced,offset,section);_status.Text=setting.Label+" saved · Restart the game to apply.";}
            catch(Exception ex){_status.Text=ex.Message;}
        }
        var values=setting.Type=="bool"?new[]{"false","true"}:setting.Values;
        var labels=setting.Type=="bool"?new[]{"Off","On"}:setting.Choices;
        for(int i=0;i<values.Length;i++){string option=values[i];_actions.Add(new PlayAction(labels[i]+(option==value?" · Current":""),()=>Save(option)));}
        if(values.Length==0)
        {
            if(setting.Type is "int" or "uint" or "float" && double.TryParse(value,System.Globalization.CultureInfo.InvariantCulture,out var number))
            {
                double step=setting.Step>0?setting.Step:1;
                foreach(int direction in new[]{-1,1}){double next=number+step*direction;_actions.Add(new PlayAction((direction<0?"Decrease":"Increase")+" · "+next,()=>Save(next.ToString(System.Globalization.CultureInfo.InvariantCulture))));}
            }
            _actions.Add(new PlayAction("Type a value",async()=>{await EmulatorSettingsPage.EditAsync(this,_state,_engine,_game.Id,setting);SettingsMenu(advanced,offset,section);}));
        }
        _actions.Add(new PlayAction("Use inherited default",()=>Save(null)));
        _actions.Add(new PlayAction("Back to settings",()=>SettingsMenu(advanced,offset,section)));
        _status.Text=setting.Label+" · "+setting.Display(value)+" · Restart required.";RebuildPlayButtons();
        return Task.CompletedTask;
    }
    private void RebuildPlayButtons()
    {
        _playPanel.Clear(); _playPanel.Add(_status); _playButtons.Clear();
        foreach(var action in _actions)
        {
            var captured=action; var button=new Button { Text=captured.Title };
            if(captured.Title=="Start") Chrome.Primary(button); else Chrome.Plain(button);
            button.Clicked+=(_,_)=>captured.Run(); _playButtons.Add(button); _playPanel.Add(button);
        }
        _optionFocus=0; PublishOptions();
    }
    private void BackFromGraphics()
    {
        if(_graphicsReturnActions is null) return;
        _actions.Clear(); _actions.AddRange(_graphicsReturnActions); _graphicsReturnActions=null; RebuildPlayButtons();
    }
    private async Task ChangeResolutionAsync(int resolution)
    {
        if(_graphicsBusy||_session is null||_running!=1) return;
        _graphicsBusy=true;
        try
        {
            await Task.Run(()=>_session.InternalResolution(resolution));
            var setting=EmulatorSettings.Schema(_engine).FirstOrDefault(s=>s.Key==EmulatorSettings.ResolutionKey(_engine));
            if(setting is not null && _state.Catalog is {} catalog)EmulatorSettings.Save(catalog,_engine,_game.Id,setting,resolution.ToString(System.Globalization.CultureInfo.InvariantCulture));
            _state.Catalog?.SetMetadataValue("graphics-resolution-"+_game.Id,resolution.ToString());
            _status.Text=$"Internal resolution requested: {resolution}×. Higher values use more GPU power. Resume to continue.";
            BackFromGraphics();
        }
        catch(Exception ex) { _status.Text="Graphics: "+ex.Message; }
        finally { _graphicsBusy=false; PublishOptions(); }
    }
    private async Task GraphicsAsync()
    {
        if(_running!=1||_session is null) { _status.Text="Start the game before changing graphics."; return; }
        if(_graphicsBusy||!_stateWork.IsCompleted||_starting==1) { _status.Text="Wait for the current operation to finish."; return; }
        _graphicsBusy=true;
        try
        {
            Pause();
            int current=await Task.Run(()=>_session.InternalResolution());
            _graphicsReturnActions=_actions.ToArray(); _actions.Clear();
            for(int i=1;i<=4;i++)
            {
                int value=i; _actions.Add(new PlayAction($"{i}×"+(i==1?" · Native":"")+(i==current?" · Current":""),()=>_ = ChangeResolutionAsync(value)));
            }
            _actions.Add(new PlayAction("Back to pause menu",BackFromGraphics));
            _status.Text="Internal resolution · Higher values use more GPU power. This choice is saved for this game on this device.";
            RebuildPlayButtons();
        }
        catch(Exception ex) { _status.Text="Graphics: "+ex.Message; }
        finally { _graphicsBusy=false; PublishOptions(); }
    }
    private readonly System.Diagnostics.Stopwatch _playClock = new();
    private string _playSessionId = Guid.NewGuid().ToString("N");
    private IDispatcherTimer? _playClockTimer;
    private DateTimeOffset _playLastAt;
    private Task _checkpointWrite=Task.CompletedTask;

    private void CheckpointPlay(bool final=false)
    {
        if (_playClock.Elapsed > TimeSpan.Zero && (final||_checkpointWrite.IsCompleted))
        {
            if (_playClock.IsRunning) _playLastAt = DateTimeOffset.UtcNow;
            var catalog=_state.Catalog;var session=_playSessionId;var elapsed=_playClock.Elapsed;var at=_playLastAt;
            _checkpointWrite=_checkpointWrite.ContinueWith(_=>
            {
                try{catalog?.CheckpointPlay(session,_game.Id,elapsed,at);}
                catch(Exception ex){System.Diagnostics.Debug.WriteLine("Playtime checkpoint: "+ex.Message);}
            },CancellationToken.None,TaskContinuationOptions.None,TaskScheduler.Default);
        }
    }

    private Task<bool> StartPs2Async(string gamePath, string? bios, string saveDirectory)
    {
        var session = _session;
        var surface = _surface.Surface;
        return _ps2StartTask = Task.Run(() => session is not null && session.Start(gamePath, surface, bios, saveDirectory));
    }

    public void QuickSave()
    {
        ShowOptions();
        if (_engine == EmulatorEngine.Xbox)
        {
            _status.Text = "Xbox: save in the game's own menu, then Exit to library to sync. Use Continue/Load inside the game to restore progress.";
            return;
        }
        if (_starting == 1)
        {
            _status.Text = "Starting the game and checking its latest save…";
            return;
        }
        if (!_stateWork.IsCompleted)
        {
            _status.Text = "A save or load is already in progress…";
            return;
        }
        if (_running != 1 || _stateCapture is null)
        {
            _status.Text = "Start the game before saving a state.";
            return;
        }
        _status.Text = "Menu + Select · Saving state…";
        _stateWork = StateActionAsync(false);
    }

    private void LoadGameState()
    {
        if (_running == 1 && _stateWork.IsCompleted)
            _stateWork = StateActionAsync(true);
    }

    private async Task StateActionAsync(bool load)
    {
        int statusVersion=++_stateStatusVersion;
        try
        {
            if (_stateCapture is null)
                return;
            ShowOptions();
            _status.Text = load ? "Finding saved states…" : "Saving state…";
            await AfterDisplayCommitAsync();
            if (load)
            {
                // A local load must not wait behind minutes of unreachable
                // peer/catalog transfers. Newly synced states appear next time.
                _=SyncAfterStopAsync();
                var states = await Task.Run(() => _stateCapture.AvailableAsync(includeOtherDevices: true));
                if (states.Count == 0)
                {
                    _status.Text = "No states are available for this exact game and the supported emulator builds. Sync both devices first.";
                    return;
                }
                var choices = states.Take(20).ToArray();
                var labels = choices.Select((s, i) => $"{i + 1}. {s.CreatedAt.ToLocalTime():g} · {s.AuthorDeviceId}"
                    + (_stateCapture.RequiresCompatibilityCheck(s) ? " · check other-device format" : "")).ToArray();
                var selected = await DisplayActionSheetAsync("Load state", "Cancel", null, labels);
                var index = Array.IndexOf(labels, selected);
                if (index < 0)
                {
                    _status.Text = "Load cancelled.";
                    return;
                }
                var candidate = choices[index];
                if (_stateCapture.RequiresCompatibilityCheck(candidate)
                    && !await DisplayAlertAsync("Try other-device state?",
                        "This emulator will check the state format. Loading across these builds is not yet verified for this game. Your original saved state is kept.", "Try load", "Cancel"))
                    return;
                _status.Text = "Checking and loading state…";
                await Task.Run(() => _stateCapture.LoadAsync(candidate, allowOtherDevice: true));
                Resume();
                DismissOptions();
                _status.Text = "State loaded. Save a new state here to enable automatic resume on this device.";
            }
            else
            {
                var saved = await Task.Run(() => _stateCapture.SaveAsync());
                _status.Text = $"State saved at {saved.CreatedAt.ToLocalTime():t}. Syncing in the background…";
                _=SyncSavedStateAsync(saved,statusVersion);
            }
        }
        catch (Exception ex)
        {
            if (load) Pause();
            _status.Text = (load ? "State not loaded: " : "State not saved: ") + ex.Message;
        }
    }

    int _stateStatusVersion;
    async Task SyncSavedStateAsync(GameStateRecord saved,int version)
    {
        try
        {
            await _state.SyncAllAsync();
            if(!_pageGone&&_running==1&&version==_stateStatusVersion)
                _status.Text=$"State saved at {saved.CreatedAt.ToLocalTime():t}. {_state.SaveSyncText(_game.Id)}";
        }
        catch(Exception ex)
        {
            if(!_pageGone&&_running==1&&version==_stateStatusVersion)
                _status.Text=$"State saved locally at {saved.CreatedAt.ToLocalTime():t}. Sync pending: {ex.Message}";
        }
    }

    public EmulatorPage(AppState state, LibraryEntry game)
    {
        _state = state;
        _game = game;
        Title = game.Title;
        BackgroundColor = Palette.Background;
        _surface.SurfaceChanged += (_, _) =>
        {
            ResizeToSurface();
            TryAutoStart();
        };
        _surface.HostSizeChanged += (_, _) => ResizeToSurface();
        var engine = EmulatorChoice.For(game.SystemName, System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture);
        _engine = engine ?? EmulatorEngine.Dolphin;
#if ANDROID
        if (engine == EmulatorEngine.Ppsspp)
            _surface.PreferredFrameRate = 60;
#endif
        if (engine is null)
        {
            _biosSystem = null;
            Content = new Label
            {
                Padding = Chrome.Thick(20),
                FontSize = Chrome.Dp(16),
                TextColor = Palette.Text,
                HorizontalTextAlignment = TextAlignment.Start,
                Text = "This system is not played from this page."
            };
            return;
        }
        RecentPlay.Remember(game.Id);
        _biosSystem = _engine switch
        {
            EmulatorEngine.ArmsX2 or EmulatorEngine.Pcsx2 => LibrarySystem.PlayStation2Bios,
            EmulatorEngine.SwanStation => LibrarySystem.PlayStationBios,
            EmulatorEngine.Flycast => LibrarySystem.DreamcastSystem,
            EmulatorEngine.Cemu => LibrarySystem.WiiUSystem,
            EmulatorEngine.Xbox when !OperatingSystem.IsAndroid() => LibrarySystem.XboxBios,
            _ => null
        };
        bool libretro = EmulatorChoice.UsesLibretro(_engine);
        _playable = true;
        ToolbarItems.Add(new ToolbarItem { Text = "Options", Command = new Command(ToggleOptions) });
        _safeAreaEdges = SafeAreaEdges;
        if (_biosSystem is not null)
            _actions.Add(new PlayAction("Choose folder", () => _ = PickFolderAsync()));
        _actions.Add(new PlayAction("Start", () => _ = StartAsync()));
        _actions.Add(new PlayAction("Pause", Pause));
        if (_engine == EmulatorEngine.Xbox360)
            _actions.Add(new PlayAction("Resume", DismissOptions));
        else
            _actions.Add(new PlayAction("Resume", Resume));
#if ANDROID
        if (_engine == EmulatorEngine.Cemu)
        {
            _surface.WiiUGamePadTouch = (x, y, pressed) =>
                _session?.PresentWiiUGamePadTouch(x, y, pressed && _running == 1 && !_optionsOpen && _finished == 0);
            _actions.Add(new PlayAction("Switch Wii U display", () =>
            {
                if (_running == 1 && _session?.SwitchWiiUGamePadScreen() == true)
                {
                    DismissOptions();
                    Resume();
                }
            }));
        }
#endif
        if (_engine != EmulatorEngine.Xbox360 && !libretro)
        {
            if (_engine != EmulatorEngine.Xbox) _actions.Add(new PlayAction("Graphics · Internal resolution", () => _ = GraphicsAsync()));
            _actions.Add(new PlayAction("Emulator settings", () => SettingsMenu()));
            _actions.Add(new PlayAction("Advanced options", () => SettingsMenu(true)));
        }
        if (_engine is not (EmulatorEngine.Xbox or EmulatorEngine.Xbox360) && !libretro)
        {
            _actions.Add(new PlayAction("Save state", QuickSave));
            _actions.Add(new PlayAction("Load state", LoadGameState));
        }
        _actions.Add(new PlayAction("Stop", () => _ = StopAsync()));
        _fullscreenAction = new PlayAction("Fullscreen", ToggleFullscreen);
        _actions.Add(_fullscreenAction);
        if (_engine is not (EmulatorEngine.Xbox or EmulatorEngine.Xbox360) && !libretro)
            _actions.Add(new PlayAction("Start without state", () => _ = StartWithoutStateAsync()));
        _actions.Add(new PlayAction("Back to library", LeavePlay));
        _status.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == "Text")
                PublishOptions();
        };
        var back = new Button
        {
            Text = "Back",
            AutomationId = "FullscreenBack",
            TextColor = Palette.Text,
            BackgroundColor = Palette.Background,
            BorderColor = Palette.Line,
            BorderWidth = Math.Max(1, Chrome.Dp(1)),
            FontSize = Chrome.Dp(17),
            CornerRadius = 0,
            Padding = Chrome.Thick(18, 8),
            WidthRequest = Chrome.Dp(124),
            HeightRequest = Chrome.Dp(44),
            MinimumWidthRequest = Chrome.Dp(124),
            MinimumHeightRequest = Chrome.Dp(44),
            HorizontalOptions = LayoutOptions.Start,
            VerticalOptions = LayoutOptions.Start,
            Margin = Chrome.Thick(20),
            ZIndex = 3,
            IsVisible = false
        };
        back.Clicked += (_, _) => LeavePlay();
        _backButton = back;
        _surface.BackOverlay = back;
        _surface.PointerActivity += (_, _) => NotePointer(null);
        _surface.BackOverlayClicked += (_, _) => LeavePlay();
        _surface.OptionClicked += (_, index) => ActivateOption(index);
        _surface.NativeOptionsChanged += (_, _) => PublishOptions();
        _playPanel.Add(_status);
        foreach (var action in _actions)
        {
            var captured = action;
            var button = new Button { Text = captured.Title };
            if (captured.Title == "Start")
                Chrome.Primary(button);
            else
                Chrome.Plain(button);
            button.Clicked += (_, _) => captured.Run();
            _playButtons.Add(button);
            _playPanel.Add(button);
        }
        var root = new Grid { BackgroundColor = Palette.Background };
        root.GestureRecognizers.Add(PointerWatch());
        _surface.GestureRecognizers.Add(PointerWatch());
        _surface.ZIndex = 0;
        root.Add(_surface);
        _playScroll = new ScrollView
        {
            Content = _playPanel,
            ZIndex = 2,
            IsVisible = false,
        };
        root.Add(_playScroll);
        root.Add(back);
        Content = root;
        _status.Text = "Ready.";
        PublishOptions();
        SizeChanged += (_, _) =>
        {
            if (_fullscreen)
                FitSurface();
            else
                FitPlayView();
            TryAutoStart();
        };
    }

    PointerGestureRecognizer PointerWatch()
    {
        var pointer = new PointerGestureRecognizer();
        pointer.PointerMoved += (_, args) => NotePointer(args.GetPosition(this));
        return pointer;
    }

    public void ToggleFullscreen() => SetFullscreen(!_fullscreen);

    public void ExitFullscreen()
    {
        if (_fullscreen)
            SetFullscreen(false);
    }

    protected override bool OnBackButtonPressed()
    {
        var action = PlayControllerMap.East(_optionsOpen, _fullscreen, OperatingSystem.IsAndroid());
        if(action==PlayEastAction.ShowOptions){ShowOptions();return true;}
        if (action == PlayEastAction.ExitFullscreen)
        {
            SetFullscreen(false);
            return true;
        }
        if (action == PlayEastAction.DismissOptions)
        {
            BackInOptions();
            return true;
        }
        return base.OnBackButtonPressed();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
#if ANDROID
        if (_engine == EmulatorEngine.Cemu && Microsoft.Maui.ApplicationModel.Platform.CurrentActivity is { } activity)
        {
            _orientationBeforeWiiU ??= activity.RequestedOrientation;
            activity.RequestedOrientation = Android.Content.PM.ScreenOrientation.SensorLandscape;
        }
#endif
        SetFullscreen(true);
        TryAutoStart();
    }

    protected override async void OnDisappearing()
    {
        _pageGone = true;
        HideBackOverlay();
        if (_running == 1 || _starting == 1 || _finish is not null)
            await FinishAsync();
        else
            if (OperatingSystem.IsWindows() && _engine == EmulatorEngine.Ppsspp && _session is { } previousPsp)
                await Task.Run(previousPsp.Dispose);
            else
                _session?.Dispose();
        if (OperatingSystem.IsAndroid() && _fullscreen) ExitFullscreen();
#if ANDROID
        if (_orientationBeforeWiiU is { } orientation && Microsoft.Maui.ApplicationModel.Platform.CurrentActivity is { } activity)
        {
            _orientationBeforeWiiU = null;
            activity.RequestedOrientation = orientation;
        }
#endif
        base.OnDisappearing();
    }

    // Back handles the options overlay before changing the display mode.
    // Android keeps immersive play until Exit fullscreen is chosen explicitly.
    // Stop finishes before the pop. Popping first resizes the picture while
    // the emulator is still running, and that resize is the same stack as the stop.
    public async void LeavePlay()
    {
        if (!_playable || Interlocked.Exchange(ref _leaving, 1) == 1)
            return;
        HideBackOverlay();
        try
        {
            if (_running == 1 || _starting == 1 || _finish is not null)
                await FinishAsync();
        }
        catch (Exception ex)
        {
            _status.Text = ex.Message;
        }
        var navigation = Navigation;
        if(navigation?.NavigationStack.Any(page=>page is HomePage)==true)
        {
            await navigation.PopToRootAsync();
            return;
        }
        if (navigation?.NavigationStack is { Count: > 1 })
        {
            await navigation.PopAsync();
            return;
        }
        if (navigation?.ModalStack is { Count: > 0 })
        {
            await navigation.PopModalAsync();
            return;
        }
        Interlocked.Exchange(ref _leaving, 0);
    }

    void NotePointer(Point? position)
    {
        if (!_fullscreen || _backButton is null)
            return;
        if (position is Point point)
        {
            if (_havePointer && Math.Abs(point.X - _pointerX) < 1 && Math.Abs(point.Y - _pointerY) < 1)
                return;
            _havePointer = true;
            _pointerX = point.X;
            _pointerY = point.Y;
        }
        _lastPointerMs = Environment.TickCount64;
        if (!_backButton.IsVisible)
        {
            _surface.BackOverlayVisible = true;
            _backButton.IsVisible = true;
        }
        EnsureBackTimer();
    }

    void EnsureBackTimer()
    {
        if (_backTimer is not null)
            return;
        var dispatcher = Dispatcher;
        if (dispatcher is null)
            return;
        _backTimer = dispatcher.CreateTimer();
        _backTimer.Interval = TimeSpan.FromMilliseconds(200);
        _backTimer.IsRepeating = true;
        _backTimer.Tick += OnBackIdle;
        _backTimer.Start();
    }

    void OnBackIdle(object? sender, EventArgs e)
    {
        if (!_fullscreen || _backButton is not { IsVisible: true })
        {
            StopBackTimer();
            return;
        }
        if (Environment.TickCount64 - _lastPointerMs >= BackIdleMs)
            HideBackOverlay();
    }

    void HideBackOverlay()
    {
        StopBackTimer();
        if (_backButton is not null)
            _backButton.IsVisible = false;
        _surface.BackOverlayVisible = false;
    }

    void StopBackTimer()
    {
        if (_backTimer is null)
            return;
        _backTimer.Tick -= OnBackIdle;
        _backTimer.Stop();
        _backTimer = null;
    }

    public bool OptionsOpen => _optionsOpen;

    public void BackInOptions()
    {
        if(_graphicsReturnActions is not null){BackFromGraphics();return;}
        DismissOptions();
    }

    public void ToggleOptions()
    {
        if (!_playable)
            return;
        if (_optionsOpen)
            DismissOptions();
        else
            ShowOptions();
    }

    public void MoveOption(int direction)
    {
        if (!_optionsOpen || direction == 0 || _actions.Count == 0)
            return;
        if (_optionFocus < 0)
            _optionFocus = direction > 0 ? 0 : _actions.Count - 1;
        else
            _optionFocus = (_optionFocus + (direction > 0 ? 1 : -1) + _actions.Count) % _actions.Count;
        PublishOptions();
    }

    public bool ActivateFocusedOption()
    {
        if (!_optionsOpen || (uint)_optionFocus >= (uint)_actions.Count)
            return false;
        _actions[_optionFocus].Run();
        return true;
    }

    public void DismissOptions()
    {
        if (!_optionsOpen)
            return;
        BackFromGraphics();
        _optionsOpen = false;
        PublishOptions();
        if (_engine == EmulatorEngine.Xbox360 && _running == 1)
            Resume();
    }

    private void ShowOptions()
    {
        if (!_playable)
            return;
        _optionsOpen = true;
        _optionFocus = _engine == EmulatorEngine.Xbox360 && _running == 1
            ? _actions.FindIndex(action => action.Title == "Resume")
            : _actions.Count > 0 ? 0 : -1;
        if (_engine == EmulatorEngine.Xbox360 && _running == 1)
            Pause();
        PublishOptions();
    }

    private void SetFullscreen(bool enabled)
    {
        if (_fullscreen == enabled || !_playable)
            return;
        _fullscreen = enabled;
        HideBackOverlay();
        _havePointer = false;
        if (_fullscreenAction is not null)
            _fullscreenAction.Title = enabled ? "Exit fullscreen" : "Fullscreen";
        _surface.FillWindow = enabled;
        NavigationPage.SetHasNavigationBar(this, !enabled);
        SafeAreaEdges = enabled ? SafeAreaEdges.None : _safeAreaEdges;
        BackgroundColor = enabled ? Colors.Black : Palette.Background;
#if ANDROID
        if (_engine == EmulatorEngine.Cemu)
        {
            if (Content is Grid playView)
            {
                playView.SafeAreaEdges = enabled ? SafeAreaEdges.None : SafeAreaEdges.Default;
                playView.BackgroundColor = BackgroundColor;
            }
            if (enabled && Window?.Page is NavigationPage navigation)
            {
                _wiiuFullscreenNavigation = navigation;
                _navigationBackgroundBeforeWiiU = navigation.BackgroundColor;
                navigation.BackgroundColor = Colors.Black;
            }
            else if (_wiiuFullscreenNavigation is { } fullscreenNavigation)
            {
                fullscreenNavigation.BackgroundColor = _navigationBackgroundBeforeWiiU;
                _wiiuFullscreenNavigation = null;
            }
        }
#endif
        _surface.HorizontalOptions = LayoutOptions.Fill;
        _surface.VerticalOptions = LayoutOptions.Fill;
        if (enabled)
            FitSurface();
        else
            FitPlayView();
        PublishOptions();
    }

    private void FitSurface()
    {
        if (!_fullscreen)
            return;
        FitToPage();
    }

    // Windowed play uses the page's real points. Chrome scale is only for the
    // controls, so a 2× display does not leave the picture in a short slot.
    private void FitPlayView()
    {
        if (_fullscreen)
            return;
        FitToPage();
    }

    private void FitToPage()
    {
        var width = Width;
        var height = Height;
        if (width <= 1 || height <= 1)
            return;
        if (Math.Abs(_surface.WidthRequest - width) > 0.5)
            _surface.WidthRequest = width;
        if (Math.Abs(_surface.HeightRequest - height) > 0.5)
            _surface.HeightRequest = height;
    }

    private async Task PickFolderAsync()
    {
        if (_biosSystem is not { } system)
            return;
        try
        {
            var error = await SystemFolders.PickAsync(system);
            if (error is not null)
                _status.Text = error;
        }
        catch (Exception ex)
        {
            _status.Text = ex.Message;
        }
    }

    private string? SourcePath()
    {
        var path = _state.Catalog?.SourcePath(_game.Id);
        if (string.IsNullOrWhiteSpace(path))
            return null;
#if ANDROID
        if (_engine == EmulatorEngine.Xbox360 && path.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
            return path;
#endif
        try
        {
            return File.Exists(path) ? path : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private async Task StartWithoutStateAsync()
    {
        if (_starting == 1 || !_stateWork.IsCompleted)
        {
            _status.Text = "Wait for the current start, save or load to finish.";
            return;
        }
        await StopAsync();
        if (!_pageGone) await StartAsync(resumeLatest: false);
    }

    private async Task StartAsync(bool resumeLatest = true)
    {
        if (OperatingSystem.IsAndroid() && _engine == EmulatorEngine.Cemu && _surface.SurfaceWidth <= _surface.SurfaceHeight)
            return;
        if (Interlocked.Exchange(ref _starting, 1) == 1)
            return;
        if (OperatingSystem.IsAndroid() && _engine == EmulatorEngine.Cemu)
            SetFullscreen(true);
        _stateStatusVersion++;
        DismissOptions();
        var failed = false;
        var startup=System.Diagnostics.Stopwatch.StartNew();
        void StartupStage(string phase)
        {
#if ANDROID
            Android.Util.Log.Info("RetroHubStartup",$"{_engine} {phase}: {startup.ElapsedMilliseconds} ms");
#else
            System.Diagnostics.Debug.WriteLine($"RetroHub startup {_engine} {phase}: {startup.ElapsedMilliseconds} ms");
#endif
        }
        try
        {
            await _state.EnsureAsync();
            if (_state.Catalog is null || _state.Files is null)
            {
                failed = true;
                return;
            }
            SystemFolders.GameRoots();
            var gamePath = SourcePath();
            string? verifiedContentHash=null;
            if (gamePath is null)
            {
                var hash = _state.Catalog.GameFileHash(_game.Id);
                if (hash is null || !Identifiers.IsSha256(hash))
                {
                    _status.Text = "The game file is not on this device.";
                    failed = true;
                    return;
                }
                string playName = _state.Catalog.GameFileName(_game.Id) ?? EmulatorChoice.PlayFileName(_game.Title, _game.SystemName);
                // Bind the PSP play alias to its content identity, rather than
                // trusting a friendly filename that another ROM could share.
                if(_engine==EmulatorEngine.Ppsspp)playName=hash+Path.GetExtension(playName);
                gamePath = await Task.Run(() => _state.Files.LinkForPlay(hash, playName));
                if(_engine==EmulatorEngine.Ppsspp&&_state.Files.HasStoredContent(hash))verifiedContentHash=hash;
            }
            var saveDirectory = Path.Combine(FileSystem.Current.AppDataDirectory, "emu-saves", _game.Id);
            StartupStage("game file ready");
            if (_engine == EmulatorEngine.Xbox360)
            {
#if ANDROID
                if (_pageGone || _finished == 1) return;
                var activity = Microsoft.Maui.ApplicationModel.Platform.CurrentActivity as MainActivity
                    ?? throw new InvalidOperationException("Android player activity is unavailable.");
                _status.Text = "Starting Xbox 360.";
                var playedMs = await activity.RunXbox360Async(gamePath, _state, _game.Id, resumeLatest);
                if (playedMs > 0)
                    await Task.Run(() => _state.Catalog.CheckpointPlay(Guid.NewGuid().ToString("N"), _game.Id,
                        TimeSpan.FromMilliseconds(playedMs), DateTimeOffset.UtcNow));
                if (!_pageGone) LeavePlay();
                return;
#elif WINDOWS
                await StartXbox360Async(gamePath);
                return;
#else
                throw new PlatformNotSupportedException("Xbox 360 is unavailable on this platform.");
#endif
            }
            Directory.CreateDirectory(saveDirectory);
            var legacyResolution = await Task.Run(() =>
                EmulatorSettings.Prepare(_state.Catalog, _engine, _game.Id, saveDirectory));
            string? bios = null;
            if (_biosSystem is { } system)
            {
                bios = SystemFolders.DirectoryForPlay(system);
                if (system == LibrarySystem.XboxBios)
                    SystemFolders.ScopeXboxMachineFolder();
            }
            if (_engine == EmulatorEngine.Cemu)
            {
                try { await Task.Run(() => CemuGameProfiles.Prepare(bios, saveDirectory, directAndroid: false)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    System.Diagnostics.Trace.TraceWarning($"Could not install the default Wii U game profiles: {e.Message}");
                }
                if (_pageGone || _leaving == 1) return;
            }
            _status.Text = "Starting.";
            if (_engine == EmulatorEngine.Xbox)
            {
                _status.Text = "Checking Xbox normal saves.";
                _xboxStarted = false;
                _xboxGamePath = gamePath;
                // Publish any progress left by an interrupted previous player
                // before downloading a newer remote tip over the local files.
                if (File.Exists(Path.Combine(saveDirectory, ".xbox-save-tip")))
                    await Task.Run(() => XboxGameSave.Capture(gamePath, saveDirectory,
                        OperatingSystem.IsAndroid(), _state.Files, _state.Catalog, _game.Id, _state.Credentials.LocalDeviceId));
                // A full peer sync may wait minutes for an offline device.
                // Keep it running, but do not hold the player on a black screen.
                try { await _state.SyncAllAsync().WaitAsync(TimeSpan.FromSeconds(15)); }
                catch (TimeoutException)
                {
                    _status.Text = "Save sync continues in the background. Starting with downloaded saves.";
                }
                if (_pageGone || _finished == 1) return;
                await Task.Run(() => XboxGameSave.RestoreLatest(gamePath, saveDirectory, bios,
                    OperatingSystem.IsAndroid(), _state.Files, _state.Catalog, _game.Id));
                if (_pageGone || _finished == 1) return;
            }
#if ANDROID
            await AndroidNativeResources.EnsureAsync();
            StartupStage("native resources ready");
            if (_engine == EmulatorEngine.Xbox)
            {
                var activity = Microsoft.Maui.ApplicationModel.Platform.CurrentActivity as MainActivity
                    ?? throw new InvalidOperationException("Android player activity is unavailable.");
                _status.Text = "Playing in hakuX. Use the game's Save menu before Exit game.";
                long played = await activity.RunXboxAsync(gamePath, saveDirectory,_game.Id,_state.Credentials.LocalDeviceId);
                await Task.Run(() => _state.Catalog.CheckpointPlay(Guid.NewGuid().ToString("N"), _game.Id,
                    TimeSpan.FromMilliseconds(played), DateTimeOffset.UtcNow));
                _status.Text = "Syncing Xbox normal saves.";
                var saveHash = await Task.Run(() => XboxGameSave.Capture(gamePath, saveDirectory, true,
                    _state.Files, _state.Catalog, _game.Id, _state.Credentials.LocalDeviceId));
                // Exit returns after local saves are durable. Offline peers
                // must not strand the library behind the finished Xbox player.
                _ = _state.SyncAllAsync();
                _status.Text = saveHash is null ? "Stopped. No in-game Xbox save found."
                    : "Stopped. Xbox normal save captured. Sync continues in the background.";
                LeavePlay();
                return;
            }
#endif
            PublishOptions();
            await AfterDisplayCommitAsync();
            if (_pageGone)
                return;
            _session?.Dispose();
            _finished = 0;
            _finish = null;
            _sentWidth = 0;
            _sentHeight = 0;
            _sentSurface = 0;
            _resumeAfterSurfaceLoss = false;
            _session = EmulatorSession.Create(_engine);
            var width = _surface.SurfaceWidth > 0 ? _surface.SurfaceWidth : (int)_surface.Width;
            var height = _surface.SurfaceHeight > 0 ? _surface.SurfaceHeight : (int)_surface.Height;
            SendResize(width, height);
            // xemu's main thread waits on a semaphore while the qemu thread
            // sends window messages to this UI thread. Calling Start here
            // deadlocks both, so the play page never paints. Start Xbox on
            // its own thread and keep that thread's timer queue pumping.
            var started = OperatingSystem.IsWindows() && _engine == EmulatorEngine.Xbox
                ? await StartXboxOnPumpThread(gamePath, bios, saveDirectory)
                : OperatingSystem.IsAndroid() || OperatingSystem.IsWindows() && _engine is EmulatorEngine.Pcsx2 or EmulatorEngine.Ppsspp
                    ? await StartPs2Async(gamePath, bios, saveDirectory)
                    : _session.Start(gamePath, _surface.Surface, bios, saveDirectory);
            if (_pageGone || _finished == 1 || _session is null)
            {
                failed = true;
                return;
            }
            if (!started)
            {
                _running = 0;
                _status.Text = PlayError(gamePath, _session.LastError ?? "The emulator could not start.");
                failed = true;
                return;
            }
            _running = 1;
            StartupStage("emulator running");
            if (legacyResolution is int resolution)
            {
                try { await Task.Run(() => _session.InternalResolution(resolution)); }
                catch(Exception) { /* Older native builds retain their working default. */ }
            }
            _xboxStarted = _engine == EmulatorEngine.Xbox;
            StartPlayClock();
            if (_engine != EmulatorEngine.Xbox && _state.Catalog is not null && _state.Files is not null)
                _stateCapture = new StateCapture(_session, _state.Catalog, _state.Files, _game.Id, gamePath,
                    Path.Combine(FileSystem.Current.CacheDirectory, "state-transfer"),verifiedContentHash);
            _status.Text = "Running.";
            ResizeToSurface();
            StartupStage("display ready");
            if (_engine == EmulatorEngine.Xbox)
            {
                _status.Text = "Xbox in-game saves are ready. Choose Continue/Load inside the game's own menu.";
                DismissOptions();
            }
            else if (resumeLatest)
            {
                _stateWork = ResumeLatestStateAsync();
                await _stateWork;
                StartupStage("save resume complete");
            }
            else
            {
                _status.Text = "Started without a save state. In-game saves and state history are kept.";
                DismissOptions();
            }
        }
        catch (Exception ex)
        {
            _status.Text = ex.Message;
            failed = true;
        }
        finally
        {
            Interlocked.Exchange(ref _starting, 0);
            if (failed)
                ShowOptions();
        }
    }

    private async Task ResumeLatestStateAsync()
    {
        if (_stateCapture is not { } capture || _session is not { } session) return;
        _status.Text = "Checking the latest save state…";
        _playClock.Stop();
        // Keep the CPU loop pumping while the state request is queued.
        // Some embedded cores only drain host work while running.
        try
        {
            var restored = await Task.Run(() => capture.ResumeLatestAsync());
            if (_pageGone || _finished == 1) return;
            if(restored is null&&await Task.Run(()=>capture.HasSavedStatesAsync()))
            {
                await Task.Run(session.Pause);
                _status.Text="Saved states exist, but none can auto-resume with this emulator build. Your saves are kept. Use Load state for supported options, or Start without state.";
                ShowOptions();
                return;
            }
            await ResumeAfterLoadAsync();
            _status.Text = restored is null
                ? "Started fresh · no compatible save state on this device."
                : $"Resumed save from {restored.CreatedAt.ToLocalTime():g}.";
            DismissOptions();
        }
        catch (NotSupportedException)
        {
            if (_pageGone || _finished == 1) return;
            await ResumeAfterLoadAsync();
            _status.Text = "Started normally · this emulator build does not support state resume.";
            DismissOptions();
        }
        catch (Exception ex)
        {
            // A native restore can fail after changing the VM. Keep it paused
            // and make the failure visible instead of claiming a fresh boot.
            if (_pageGone || _finished == 1) return;
            await Task.Run(session.Pause);
            _status.Text = "Automatic resume failed; game paused. Use Load state or Resume. " + ex.Message;
            ShowOptions();
        }
    }

    private async Task ResumeAfterLoadAsync()
    {
        if (!OperatingSystem.IsAndroid() || _engine == EmulatorEngine.Dolphin && _surface.Surface == 0)
        {
            Resume();
            return;
        }
        // Native cores can wait for their CPU/GPU while leaving a state load.
        // Keep Android's input and display callbacks pumping during that wait.
        var session = _session;
        await Task.Run(() => session?.Resume());
        if (_pageGone || _finished == 1 || !ReferenceEquals(session, _session)) return;
        if (_running == 1) _playClock.Start();
    }

    private void ResizeToSurface()
    {
#if WINDOWS
        _xbox360Player?.Resize();
#endif
        if (_session is null || _running != 1)
            return;
        if (_surface.Surface == 0)
        {
            if (OperatingSystem.IsAndroid() && _engine == EmulatorEngine.Dolphin && _sentSurface != 0)
            {
                // Stop rendering before Android abandons the old window.
                // Only resume automatically if this was not a user pause.
                _resumeAfterSurfaceLoss = _playClock.IsRunning;
                _session.Pause();
                if (_playClock.IsRunning) _playLastAt = DateTimeOffset.UtcNow;
                _playClock.Stop();
                _session.Resize(0, 0, 0);
                _sentSurface = 0;
                _sentWidth = _sentHeight = 0;
            }
            return;
        }
        var width = _surface.SurfaceWidth > 0 ? _surface.SurfaceWidth : (int)_surface.Width;
        var height = _surface.SurfaceHeight > 0 ? _surface.SurfaceHeight : (int)_surface.Height;
        SendResize(width, height);
        if (_resumeAfterSurfaceLoss && width > 0 && height > 0)
        {
            _resumeAfterSurfaceLoss = false;
            Resume();
        }
    }

    private void SendResize(int width, int height)
    {
        if (_session is null || width <= 0 || height <= 0)
            return;
        if (width == _sentWidth && height == _sentHeight && _sentSurface == _surface.Surface)
            return;
        _session.Resize(width, height, _surface.Surface);
        _sentWidth = width;
        _sentHeight = height;
        _sentSurface = _surface.Surface;
    }

    private void Pause()
    {
        _resumeAfterSurfaceLoss = false;
#if WINDOWS
        _xbox360Player?.Pause();
#endif
        _session?.Pause();
        if (_playClock.IsRunning) _playLastAt = DateTimeOffset.UtcNow;
        _playClock.Stop();
        CheckpointPlay();
        if (_running == 1)
            _status.Text = "Paused.";
    }

    private void Resume()
    {
        if (OperatingSystem.IsAndroid() && _engine == EmulatorEngine.Dolphin && _surface.Surface == 0)
        {
            _resumeAfterSurfaceLoss = true;
            _status.Text = "Waiting for the game display…";
            return;
        }
#if WINDOWS
        _xbox360Player?.Resume();
#endif
        _session?.Resume();
        if (_running == 1)
        {
            _playClock.Start();
            _status.Text = "Running.";
        }
    }

    private void StartPlayClock()
    {
        _playSessionId = Guid.NewGuid().ToString("N");
        _playClock.Restart();
        _playLastAt = DateTimeOffset.UtcNow;
        _playClockTimer ??= Dispatcher.CreateTimer();
        _playClockTimer.Interval = TimeSpan.FromSeconds(5);
        _playClockTimer.Tick += PlayClockTick;
        _playClockTimer.Start();
    }

#if WINDOWS
    private async Task StartXbox360Async(string gamePath)
    {
        PublishOptions();
        await AfterDisplayCommitAsync();
        if (_pageGone) return;
        _finished = 0;
        _finish = null;
        var player = Xbox360Player.Start(gamePath, _surface.Surface);
        _xbox360Player = player;
        try
        {
            await player.WaitForWindowAsync();
            if (_pageGone || _finished == 1) return;
            var saveStatus = await player.PrepareSavesAsync(_state.Catalog!, _state.Files!, _game.Id);
            if (_pageGone || _finished == 1) return;
            _running = 1;
            StartPlayClock();
            _status.Text = saveStatus ?? "Xbox 360 running. Save in the game, then exit to sync.";
            DismissOptions();
            _ = WatchXbox360Async(player);
        }
        catch when (_pageGone || !ReferenceEquals(_xbox360Player, player))
        {
            // Navigation already stopped this startup.
        }
        catch
        {
            await FinishAsync();
            throw;
        }
    }

    private async Task WatchXbox360Async(Xbox360Player player)
    {
        try
        {
            await player.WaitForExitAsync();
            if (!ReferenceEquals(_xbox360Player, player) || _pageGone) return;
            int exitCode = player.ExitCode;
            await FinishAsync();
            if (exitCode != 0) _status.Text = $"Xenia Canary exited with code {exitCode}.";
            if (!_pageGone) ShowOptions();
        }
        catch (InvalidOperationException) when (!ReferenceEquals(_xbox360Player, player)) { }
    }
#endif

    private void PlayClockTick(object? sender, EventArgs e) => CheckpointPlay();

    private async Task StopAsync()
    {
        try
        {
            if (_running != 1)
                return;
            var wasFullscreen = _fullscreen;
            await FinishAsync();
            // The engine is already stopped, so leaving fullscreen only
            // resizes the empty play view. Doing it before the stop joins
            // xemu from inside that resize.
            if (wasFullscreen)
                ExitFullscreen();
        }
        catch (Exception ex)
        {
            _status.Text = ex.Message;
            if (_fullscreen)
                ExitFullscreen();
        }
    }

    internal Task StopForWindowCloseAsync() => StopAsync();

    private Task FinishAsync()
    {
        _finish ??= FinishCoreAsync();
        return _finish;
    }

    private async Task FinishCoreAsync()
    {
        if (Interlocked.Exchange(ref _finished, 1) == 1)
            return;
        _running = 0;
        _resumeAfterSurfaceLoss = false;
        if (_playClock.IsRunning) _playLastAt = DateTimeOffset.UtcNow;
        _playClock.Stop();
        CheckpointPlay(final:true);
        await _checkpointWrite;
        if (_playClockTimer is not null)
        {
            _playClockTimer.Stop();
            _playClockTimer.Tick -= PlayClockTick;
        }
#if WINDOWS
        if (_xbox360Player is { } xbox360)
        {
            _xbox360Player = null;
            try
            {
                await xbox360.StopAsync();
                bool captured = xbox360.ExitCode == 0 && xbox360.Saves is { } saves && await Task.Run(saves.Capture);
                _status.Text = captured ? "In-game save captured. Syncing with paired devices…" : "Xbox 360 stopped.";
                _ = SyncAfterStopAsync();
            }
            finally { xbox360.Dispose(); }
            return;
        }
#endif
        // Keep the HWND and session alive while PS2's boot worker can still
        // send messages to them. Awaiting keeps the UI message loop available.
        if (_ps2StartTask is { } boot)
        {
            try { await boot; }
            catch (Exception) { }
            _ps2StartTask = null;
        }
        await _stateWork;
        _stateCapture = null;
        // The click is still inside the display-link commit. Stopping here
        // joins the emulator on that stack, and the commit never finishes.
        await AfterDisplayCommitAsync();
        // The Xbox pump thread owns xemu shutdown. Destroying its timer
        // window from this thread fails, and a blocking join would freeze
        // the messages xemu still sends here.
        StopXboxPump();
        string? hash = null;
        try
        {
            if (_session is not null && _state.Files is not null && _state.Catalog is not null)
            {
                var saveDirectory = Path.Combine(FileSystem.Current.AppDataDirectory, "emu-saves", _game.Id);
                if (_engine == EmulatorEngine.Xbox)
                {
                    _session.Stop();
                    if (_xboxStarted && _xboxGamePath is not null)
                        hash = await Task.Run(() => XboxGameSave.Capture(_xboxGamePath, saveDirectory,
                            OperatingSystem.IsAndroid(), _state.Files, _state.Catalog, _game.Id, _state.Credentials.LocalDeviceId));
                    _xboxStarted = false;
                }
                else if (OperatingSystem.IsAndroid() || OperatingSystem.IsWindows() && _engine == EmulatorEngine.Ppsspp)
                    // DXGI can send messages to the host HWND during teardown.
                    // Keep the UI message loop available while the core stops.
                    hash = await Task.Run(() => SaveCapture.AfterStop(_session, saveDirectory, _state.Files, _state.Catalog, _game.Id, _state.Credentials.LocalDeviceId));
                else
                    hash = SaveCapture.AfterStop(_session, saveDirectory, _state.Files, _state.Catalog, _game.Id, _state.Credentials.LocalDeviceId);
            }
        }
        finally
        {
            _session?.Dispose();
            _session = null;
        }
        // Local capture is durable before this point. Catalog/art transfers can
        // take minutes; let the user leave play while the normal sync continues.
        _ = SyncAfterStopAsync();
        _status.Text = hash is null
            ? "Stopped. The engine wrote no save files."
            : "Stopped. The save snapshot is in the library sync.";
    }

    private async Task SyncAfterStopAsync()
    {
        try { await _state.SyncAllAsync(); }
        catch(OperationCanceledException) { }
        catch(Exception ex) { System.Diagnostics.Debug.WriteLine("Post-game sync: "+ex.Message); }
    }

    // MainThread.BeginInvokeOnMainThread always queues. Dispatcher.Dispatch
    // runs inline when this method is already on the UI thread, which would
    // stay inside the commit that delivered the click.
    private static Task AfterDisplayCommitAsync()
    {
        var done = new TaskCompletionSource();
        MainThread.BeginInvokeOnMainThread(() => done.TrySetResult());
        return done.Task;
    }

    private Task<bool> StartXboxOnPumpThread(string gamePath, string? bios, string saveDirectory)
    {
        var session = _session;
        var surface = _surface.Surface;
        if (session is null)
            return Task.FromResult(false);
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Volatile.Write(ref _xboxPump, 1);
        var thread = new Thread(() =>
        {
            var ok = false;
            try
            {
                ok = session.Start(gamePath, surface, bios, saveDirectory);
            }
            catch (Exception)
            {
                ok = false;
            }
            done.TrySetResult(ok);
            if (!ok)
                return;
            while (Volatile.Read(ref _xboxPump) == 1)
                DispatchXboxMessages(8);
            try
            {
                session.Stop();
            }
            catch (Exception)
            {
            }
        })
        {
            IsBackground = true,
            Name = "RetroHub xemu"
        };
        _xboxThread = thread;
        thread.Start();
        return done.Task;
    }

    private void StopXboxPump()
    {
        Volatile.Write(ref _xboxPump, 0);
        var thread = _xboxThread;
        _xboxThread = null;
        if (thread is null)
            return;
        var until = Environment.TickCount64 + 20000;
        while (thread.IsAlive && Environment.TickCount64 < until)
            DispatchXboxMessages(15);
    }

    private static void DispatchXboxMessages(int waitMs)
    {
#if WINDOWS
        if (waitMs > 0)
            MsgWaitForMultipleObjects(0, 0, 0, (uint)waitMs, 0x04FF);
        while (PeekMessageW(out var msg, 0, 0, 0, 1) != 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
#else
        if (waitMs > 0)
            Thread.Sleep(waitMs);
#endif
    }

#if WINDOWS
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMsg
    {
        public nint Hwnd;
        public uint Message;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public int X;
        public int Y;
    }

    [DllImport("user32")]
    private static extern uint MsgWaitForMultipleObjects(uint count, nint handles, int waitAll, uint milliseconds, uint wakeMask);

    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern int PeekMessageW(out NativeMsg message, nint hwnd, uint filterMin, uint filterMax, uint remove);

    [DllImport("user32")]
    private static extern int TranslateMessage(ref NativeMsg message);

    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern nint DispatchMessageW(ref NativeMsg message);
#endif

    private void TryAutoStart()
    {
        if (!_playable || _pageGone || _running == 1 || _starting == 1)
            return;
        if (_surface.Surface == 0 || _surface.SurfaceWidth < 2 || _surface.SurfaceHeight < 2)
            return;
        if (OperatingSystem.IsAndroid() && _engine == EmulatorEngine.Cemu && _surface.SurfaceWidth <= _surface.SurfaceHeight)
            return;
        if (Interlocked.CompareExchange(ref _startOnce, 1, 0) != 0)
            return;
        _ = StartAsync();
    }

    private void PublishOptions()
    {
        var titles = new string[_actions.Count];
        for (var i = 0; i < _actions.Count; i++)
            titles[i] = _actions[i].Title;
        _surface.SetOptions(new PlayOptionsState
        {
            Visible = _optionsOpen,
            Note = "",
            Status = OneLine(_status.Text),
            Folder = null,
            Buttons = titles,
            Focused = _optionsOpen ? _optionFocus : -1
        });
        for (var i = 0; i < _playButtons.Count && i < _actions.Count; i++)
        {
            _playButtons[i].Text = _actions[i].Title;
            var selected = _optionsOpen && i == _optionFocus;
            _playButtons[i].BackgroundColor = selected ? Palette.Text : Palette.Background;
            _playButtons[i].TextColor = selected ? Palette.Background : Palette.Text;
            _playButtons[i].BorderColor = selected ? Palette.Text : Palette.Line;
        }
        // Mac draws this panel in AppKit. Windows has no native options overlay.
        // The owned play window covers the page. Keep it hidden until a start is
        // in progress or a core is drawing, and while the options panel is closed.
        // Showing it before the native start gives Dolphin and xemu a visible HWND.
        var presenting = OperatingSystem.IsWindows() && !_optionsOpen && (_running == 1 || _starting == 1);
        _surface.HostPresenting = presenting;
        _playPanel.IsVisible = !_surface.NativeOptionsDrawn && (_optionsOpen || (OperatingSystem.IsWindows() && !presenting));
        if (_playScroll is not null)
        {
            _playScroll.IsVisible = _playPanel.IsVisible;
            if (_optionsOpen && !_surface.NativeOptionsDrawn && (uint)_optionFocus < (uint)_playButtons.Count)
            {
                var selected = _playButtons[_optionFocus];
                Dispatcher.Dispatch(async () =>
                {
                    // A graphics submenu replaces the buttons before this queued
                    // callback runs. Scrolling a detached button throws on WinUI.
                    if (!_playScroll.IsVisible || !_optionsOpen || selected.Parent != _playPanel || !_playButtons.Contains(selected)) return;
                    try { await _playScroll.ScrollToAsync(selected, ScrollToPosition.MakeVisible, false); }
                    catch (ArgumentException) when (selected.Parent != _playPanel) { }
                    catch (InvalidOperationException) when (selected.Parent != _playPanel || _pageGone) { }
                });
            }
        }
    }

    string PlayError(string gamePath, string error)
    {
        if (_engine != EmulatorEngine.Dolphin || !IsNkit(gamePath))
            return error;
        if (error.Contains("could not read", StringComparison.OrdinalIgnoreCase))
            return "Dolphin could not read this NKit image.";
        if (error.Contains("could not start the game", StringComparison.OrdinalIgnoreCase))
            return "Dolphin could not start this NKit image.";
        return error;
    }

    static bool IsNkit(string path)
    {
        if (path.Contains(".nkit", StringComparison.OrdinalIgnoreCase))
            return true;
        try
        {
            using var file = File.OpenRead(path);
            if (file.Length < 0x204)
                return false;
            file.Position = 0x200;
            Span<byte> magic = stackalloc byte[4];
            return file.Read(magic) == 4 && magic[0] == (byte)'N' && magic[1] == (byte)'K' && magic[2] == (byte)'I' && magic[3] == (byte)'T';
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    static string OneLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";
        return text.Replace('\r', ' ').Replace('\n', ' ').Trim();
    }

    private void ActivateOption(int index)
    {
        if ((uint)index >= (uint)_actions.Count)
            return;
        _actions[index].Run();
    }

    sealed class PlayAction
    {
        public PlayAction(string title, Action run)
        {
            Title = title;
            Run = run;
        }

        public string Title { get; set; }
        public Action Run { get; }
    }
}
