using CoreFoundation;
using Foundation;
using GameController;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Dispatching;
using ObjCRuntime;
using RetroHub.Sync;

namespace RetroHub.App;

// GCController delivers input without a focused text field. Xbox play forwards
// that state to xemu. PSP play forwards it as a PSP pad. GameCube play forwards
// it to Dolphin's pad on port 1. The PlayStation button stays the options toggle.
static class GameControllerInput
{
    const float Engage = 0.55f;
    const float Release = 0.35f;

    static readonly object Gate = new();
    static readonly HashSet<string> Bound = new();
    static readonly List<GCController> Controllers = new();
    static readonly List<Delegate> Handlers = new();
    static readonly List<HomeWatch> Homes = new();
    static readonly Dictionary<string, AxisHold> Axes = new();
    static NSObject? _connect;
    static NSObject? _disconnect;
    static NSObject? _keyboardConnect;
    static GCKeyboardValueChangedHandler? _keys;
    static IDispatcherTimer? _timer;
    static int _started;
    static int _heldDirection;
    static bool _heldHorizontal;
    static bool _keyboardReady;
    static bool _fullscreenChord;
    static bool _presentedPad;
    static readonly SectionTriggers SectionButtons = new();
    static readonly SectionTriggers LibraryShoulders = new();
    static DateTime _nextRepeat;
    static DateTime _heldSince;

    public static void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1)
            return;
        _connect = GCController.Notifications.ObserveDidConnect((_, _) => AttachAll());
        _disconnect = GCController.Notifications.ObserveDidDisconnect((_, _) => AttachAll());
        _keyboardConnect = GCKeyboard.Notifications.ObserveDidConnect((_, _) => AttachKeyboard());
        AttachAll();
        AttachKeyboard();
        GCController.StartWirelessControllerDiscovery(() => { });
        MainThread.BeginInvokeOnMainThread(EnsureTimer);
    }

    static void AttachAll()
    {
        var alive = new HashSet<string>();
        var controllers = GCController.Controllers;
        if (controllers is not null)
        {
            foreach (var controller in controllers)
            {
                var token = Token(controller);
                alive.Add(token);
                if (Bound.Add(token))
                {
                    Controllers.Add(controller);
                    Bind(controller, token);
                }
            }
        }
        Bound.RemoveWhere(token => !alive.Contains(token));
        lock (Gate)
        {
            foreach (var id in Axes.Keys.ToArray())
            {
                var token = id[(id.LastIndexOf(':') + 1)..];
                if (!alive.Contains(token))
                    Axes.Remove(id);
            }
        }
        Publish();
    }

    static void Bind(GCController controller, string token)
    {
        // Callbacks can arrive off the UI thread. Marshal before touching controls.
        controller.HandlerQueue = DispatchQueue.MainQueue;
        var extended = controller.ExtendedGamepad;
        if (extended is not null)
        {
            BindFace(extended.ButtonA, extended.ButtonB);
            BindPad(extended.DPad, "dpad:" + token);
            BindPad(extended.LeftThumbstick, "stick:" + token);
            Watch(extended);
            BindHome(controller, extended);
            return;
        }
        var micro = controller.MicroGamepad;
        if (micro is null)
            return;
        BindFace(micro.ButtonA, null);
        BindPad(micro.Dpad, "dpad:" + token);
    }

    static void BindFace(GCControllerButtonInput? confirm, GCControllerButtonInput? back)
    {
        if (confirm is not null)
        {
            GCControllerButtonValueChanged handler = (_, _, pressed) =>
            {
                var down = pressed;
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    PushPad();
                    if (down && ControllerNavigation.PlayPadMovesFocus())
                        ControllerNavigation.Activate();
                });
            };
            Handlers.Add(handler);
            confirm.PressedChangedHandler = handler;
        }
        if (back is null)
            return;
        GCControllerButtonValueChanged backHandler = (_, _, pressed) =>
        {
            var down = pressed;
            MainThread.BeginInvokeOnMainThread(() =>
            {
                PushPad();
                if (down && ControllerNavigation.PlayPadMovesFocus())
                    ControllerNavigation.Back();
            });
        };
        Handlers.Add(backHandler);
        back.PressedChangedHandler = backHandler;
    }

    static void BindPad(GCControllerDirectionPad? pad, string id)
    {
        if (pad is null)
            return;
        GCControllerDirectionPadValueChangedHandler handler = (_, x, y) =>
        {
            var axisX = x;
            var axisY = y;
            MainThread.BeginInvokeOnMainThread(() =>
            {
                PushPad();
                Update(id, axisX, axisY);
            });
        };
        Handlers.Add(handler);
        pad.ValueChangedHandler = handler;
    }

    static void AttachKeyboard()
    {
        if (_keyboardReady)
            return;
        var input = GCKeyboard.CoalescedKeyboard?.KeyboardInput;
        if (input is null)
            return;
        _keys ??= (_, _, code, pressed) =>
        {
            var key = code;
            var down = pressed;
            MainThread.BeginInvokeOnMainThread(() => DispatchKey(key, down));
        };
        input.KeyChangedHandler = _keys;
        _keyboardReady = true;
    }

    static void DispatchKey(IntPtr code, bool pressed)
    {
        if (code == GCKeyCode.KeyF)
        {
            if (!pressed)
            {
                _fullscreenChord = false;
                return;
            }
            if (_fullscreenChord || !CommandDown() || !ShiftDown())
                return;
            _fullscreenChord = true;
            ControllerNavigation.ToggleFullscreen();
            return;
        }
        if (!pressed)
            return;
        if (code == GCKeyCode.LeftArrow)
            ControllerNavigation.Move(-1, true);
        else if (code == GCKeyCode.RightArrow)
            ControllerNavigation.Move(1, true);
        else if (code == GCKeyCode.UpArrow)
            ControllerNavigation.Move(-1, false);
        else if (code == GCKeyCode.DownArrow)
            ControllerNavigation.Move(1, false);
        else if (code == GCKeyCode.ReturnOrEnter || code == GCKeyCode.KeypadEnter)
            ControllerNavigation.Activate();
        else if (code == GCKeyCode.Escape)
            ControllerNavigation.Back();
    }

    static bool CommandDown() => Down(GCKeyCode.LeftGui) || Down(GCKeyCode.RightGui);

    static bool ShiftDown() => Down(GCKeyCode.LeftShift) || Down(GCKeyCode.RightShift);

    static bool Down(IntPtr code)
    {
        var button = GCKeyboard.CoalescedKeyboard?.KeyboardInput?.GetButton(code);
        return button is { IsPressed: true };
    }

    static void Update(string id, float x, float y)
    {
        lock (Gate)
        {
            if (!Axes.TryGetValue(id, out var hold))
            {
                hold = new AxisHold();
                Axes[id] = hold;
            }
            var threshold = hold.Engaged ? Release : Engage;
            var ax = Math.Abs(x);
            var ay = Math.Abs(y);
            var direction = 0;
            var horizontal = false;
            if (ax >= threshold || ay >= threshold)
            {
                if (ax > ay)
                {
                    horizontal = true;
                    direction = x > 0 ? 1 : -1;
                }
                else
                {
                    // GameController's Y axis is positive upward.
                    horizontal = false;
                    direction = y > 0 ? -1 : 1;
                }
            }
            hold.Engaged = direction != 0;
            hold.Direction = direction;
            hold.Horizontal = horizontal;
        }
        Publish();
    }

    static void Watch(GCExtendedGamepad extended)
    {
        GCExtendedGamepadValueChangedHandler handler = (_, _) => MainThread.BeginInvokeOnMainThread(PushPad);
        Handlers.Add(handler);
        extended.ValueChangedHandler = handler;
    }

    static bool _selectHeld;
    static void PushPad()
    {
        var source = new XboxPadSource();
        var saw = false;
        var together = false;
        var anyHeld = false;
        var controllers = GCController.Controllers;
        if (controllers is not null)
        {
            foreach (var controller in controllers)
            {
                var pad = controller.ExtendedGamepad;
                if (pad is null)
                    continue;
                saw = true;
                var physical = Read(pad);
                together |= physical.Start && physical.Back;
                anyHeld |= physical.Start || physical.Back;
                source = XboxPadSource.Merge(source, physical);
            }
        }
        if(source.Back&&!_selectHeld) ControllerNavigation.ToggleAppOptions();
        _selectHeld=source.Back;
        if (SaveChord.UpdateChord(together, anyHeld, ControllerNavigation.CanSavePlayState()))
            ControllerNavigation.OpenPlayOptions();
        ControllerNavigation.SwitchLibraryView(LibraryShoulders, source);
        int section = SectionButtons.Update(source.LeftTrigger, source.RightTrigger, ControllerNavigation.CanChangeSection());
        if (section != 0) ControllerNavigation.ChangeSection(section);
        if (SaveChord.Consuming)
            source = source with { Start = false, Back = false };
        if (!saw)
        {
            SectionButtons.Reset();
            LibraryShoulders.Reset();
            if (!_presentedPad)
                return;
            _presentedPad = false;
            PresentGuest(default, held: false);
            return;
        }
        _presentedPad = true;
        PresentGuest(source, held: true);
    }

    // Each engine consumes the one sample GameController already has. Xbox is
    static readonly ControllerMenuChord SaveChord = new();

    // not written during PSP or GameCube, so it cannot replace those buttons.
    static void PresentGuest(XboxPadSource source, bool held)
    {
        var panel = ControllerNavigation.PlayPadMovesFocus();
        var engine = ControllerNavigation.PlayEngine();
        if (engine == EmulatorEngine.Xbox)
            XboxPadMap.Present(XboxPadMap.Map(source, panel));
        else if (engine == EmulatorEngine.Ppsspp)
            PspPadMap.Present(PspPadMap.Map(source, panel));
        else if (engine == EmulatorEngine.Dolphin)
            GameCubePadMap.Present(held ? GameCubePadMap.Map(source, panel) : GameCubePadMap.Disconnected());
    }

    static XboxPadSource Read(GCExtendedGamepad pad)
    {
        var dpad = pad.DPad;
        return XboxPadMap.DualSense(
            cross: Down(pad.ButtonA),
            circle: Down(pad.ButtonB),
            square: Down(pad.ButtonX),
            triangle: Down(pad.ButtonY),
            l1: Down(pad.LeftShoulder),
            r1: Down(pad.RightShoulder),
            l2: pad.LeftTrigger is null ? 0 : pad.LeftTrigger.Value,
            r2: pad.RightTrigger is null ? 0 : pad.RightTrigger.Value,
            share: Down(pad.ButtonOptions),
            options: Down(pad.ButtonMenu),
            leftX: Axis(pad.LeftThumbstick, horizontal: true),
            leftY: Axis(pad.LeftThumbstick, horizontal: false),
            rightX: Axis(pad.RightThumbstick, horizontal: true),
            rightY: Axis(pad.RightThumbstick, horizontal: false),
            up: Down(dpad?.Up),
            down: Down(dpad?.Down),
            left: Down(dpad?.Left),
            right: Down(dpad?.Right),
            l3: Down(pad.LeftThumbstickButton),
            r3: Down(pad.RightThumbstickButton));
    }

    static bool Down(GCControllerButtonInput? button) => button is { IsPressed: true };

    static float Axis(GCControllerDirectionPad? pad, bool horizontal)
    {
        if (pad is null)
            return 0;
        var axis = horizontal ? pad.XAxis : pad.YAxis;
        return axis is null ? 0 : axis.Value;
    }

    static void Publish()
    {
        int direction;
        bool horizontal;
        bool changed;
        lock (Gate)
        {
            var chosen = Choose();
            direction = chosen.Direction;
            horizontal = chosen.Horizontal;
            changed = direction != _heldDirection || horizontal != _heldHorizontal;
            if (!changed)
                return;
            _heldDirection = direction;
            _heldHorizontal = horizontal;
            _heldSince=DateTime.UtcNow;
            _nextRepeat = _heldSince.AddMilliseconds(420);
        }
        if (direction == 0 || !ControllerNavigation.PlayPadMovesFocus())
            return;
        MainThread.BeginInvokeOnMainThread(() => ControllerNavigation.Move(direction, horizontal));
    }

    static (int Direction, bool Horizontal) Choose()
    {
        (int Direction, bool Horizontal)? stick = null;
        foreach (var pair in Axes)
        {
            if (pair.Value.Direction == 0)
                continue;
            if (pair.Key.StartsWith("dpad:", StringComparison.Ordinal))
                return (pair.Value.Direction, pair.Value.Horizontal);
            stick ??= (pair.Value.Direction, pair.Value.Horizontal);
        }
        return stick ?? (0, false);
    }

    static void EnsureTimer()
    {
        if (_timer is not null)
            return;
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
            return;
        _timer = dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(40);
        _timer.IsRepeating = true;
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
    }

    static void Tick()
    {
        AttachKeyboard();
        PollHomes();
        PushPad();
        if (!ControllerNavigation.PlayPadMovesFocus())
            return;
        int direction;
        bool horizontal;
        lock (Gate)
        {
            if (_heldDirection == 0 || DateTime.UtcNow < _nextRepeat)
                return;
            direction = _heldDirection;
            horizontal = _heldHorizontal;
            _nextRepeat = DateTime.UtcNow.AddMilliseconds(ControllerNavigation.RepeatInterval(_heldHorizontal,(DateTime.UtcNow-_heldSince).TotalMilliseconds));
        }
        ControllerNavigation.Move(direction, horizontal);
    }

    static string Token(GCController controller) => controller.Handle.ToString() ?? "0";

    // GCExtendedGamepad has no ButtonHome property. The PlayStation button is
    // the documented buttonHome selector, GCInputButtonHome.
    static void BindHome(GCController controller, GCExtendedGamepad extended)
    {
        if (!PlayControllerMap.IsHomeButton(PlayControllerMap.HomeSelector))
            return;
        var button = HomeButton(extended) ?? HomeFromProfile(controller);
        if (button is null)
            return;
        var watch = new HomeWatch { Button = button };
        lock (Gate)
            Homes.Add(watch);
        GCControllerButtonValueChanged handler = (_, _, pressed) =>
        {
            var down = pressed;
            MainThread.BeginInvokeOnMainThread(() => NoteHome(watch, down));
        };
        Handlers.Add(handler);
        button.PressedChangedHandler = handler;
    }

    static GCControllerButtonInput? HomeButton(GCExtendedGamepad extended)
    {
        var selector = new Selector(PlayControllerMap.HomeSelector);
        if (!extended.RespondsToSelector(selector))
            return null;
        return extended.PerformSelector(selector) as GCControllerButtonInput;
    }

    static GCControllerButtonInput? HomeFromProfile(GCController controller)
    {
        var profileSelector = new Selector("physicalInputProfile");
        if (!controller.RespondsToSelector(profileSelector))
            return null;
        var profile = controller.PerformSelector(profileSelector);
        if (profile is null || !profile.RespondsToSelector(new Selector("buttons")))
            return null;
        var buttons = profile.PerformSelector(new Selector("buttons"));
        var key = GCInput.ButtonHome;
        if (buttons is null || key is null)
            return null;
        var label = key.ToString() ?? "";
        if (!PlayControllerMap.IsHomeButton(label) && !PlayControllerMap.IsHomeButton("Button Home"))
            return null;
        var subscript = new Selector("objectForKeyedSubscript:");
        if (!buttons.RespondsToSelector(subscript))
            return null;
        return buttons.PerformSelector(subscript, key) as GCControllerButtonInput;
    }

    static void PollHomes()
    {
        HomeWatch[] watches;
        lock (Gate)
            watches = Homes.ToArray();
        foreach (var watch in watches)
            NoteHome(watch, watch.Button.IsPressed);
    }

    static void NoteHome(HomeWatch watch, bool pressed)
    {
        var was = watch.Down;
        watch.Down = pressed;
        if (!was && PlayControllerMap.HomePressTogglesOptions(pressed))
            ControllerNavigation.TogglePlayOptions();
    }

    sealed class HomeWatch
    {
        public GCControllerButtonInput Button = null!;
        public bool Down;
    }

    sealed class AxisHold
    {
        public int Direction;
        public bool Horizontal;
        public bool Engaged;
    }
}
