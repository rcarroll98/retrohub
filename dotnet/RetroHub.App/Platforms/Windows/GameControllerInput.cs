using System.Runtime.InteropServices;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Dispatching;
using Windows.Gaming.Input;
using RetroHub.Sync;

namespace RetroHub.App;

// Windows has no GCController. Poll the gamepad APIs instead: Windows.Gaming.Input
// covers pads the OS already maps, and XInput covers Xbox pads in an unpackaged app
// when that list stays empty. The Xbox button is the options toggle.
static class GameControllerInput
{
    const float Engage = 0.55f;
    const float Release = 0.35f;
    const ushort Guide = 0x0400;

    static readonly bool[] Live = new bool[4];
    static IDispatcherTimer? _timer;
    static StateFn? _stateEx;
    static int _events;
    static bool _winrt = true;
    static bool _xinput = true;
    static bool _presented;
    static bool _south;
    static bool _east;
    static bool _guide;
    static bool _select;
    static bool _librarySelectPending;
    static readonly ControllerMenuChord StateChord = new();
    static readonly SectionTriggers SectionButtons = new();
    static readonly SectionTriggers LibraryShoulders = new();
    static bool _stateTogether;
    static bool _stateAnyHeld;
    static bool _stickEngaged;
    static int _heldDirection;
    static bool _heldHorizontal;
    static DateTime _nextRepeat;
    static DateTime _heldSince;
    static DateTime _nextScan;
    static bool _background;

    public static void SetBackground(bool background)
    {
        _background=background;
        if(background)
        {
            _timer?.Stop(); _south=false; _east=false; _guide=false;
            _select = _librarySelectPending = false;
            _stateTogether=false; _stateAnyHeld=false; _stickEngaged=false; _heldDirection=0;
            StateChord.UpdateChord(false,false,false);
            SectionButtons.Reset();
            LibraryShoulders.Reset();
        }
        else { Arm(); _timer?.Start(); }
    }

    public static void Start(Window window)
    {
        window.Activated += (_, _) => Arm();
        Arm();
    }

    static void Arm()
    {
        if (_background) return;
        if (Interlocked.Exchange(ref _events, 1) == 0)
        {
            try
            {
                Gamepad.GamepadAdded += (_, _) => { };
                Gamepad.GamepadRemoved += (_, _) => { };
            }
            catch (Exception)
            {
            }
            LoadGuide();
        }
        if (_timer is not null)
            return;
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
            return;
        _timer = dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(16);
        _timer.IsRepeating = true;
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
    }

    static void Tick()
    {
        var sample = Read();
        var playing = ControllerNavigation.CanSavePlayState();
        var library = WindowsBackground.IsForeground && ControllerNavigation.CanToggleLibraryFullscreen();
        if (StateChord.UpdateChord(_stateTogether, _stateAnyHeld, playing || library))
        {
            if (playing)
                ControllerNavigation.OpenPlayOptions();
            else
                WindowsBackground.ToggleFullscreen();
        }
        if (!sample.Connected)
        {
            if (_presented)
            {
                _presented = false;
                PresentGuest(default, held: false);
            }
            _south = false;
            _east = false;
            _guide = false;
            _select = _librarySelectPending = false;
            _stickEngaged = false;
            SectionButtons.Reset();
            LibraryShoulders.Reset();
            Publish(0, false);
            return;
        }
        _presented = true;
        ControllerNavigation.SwitchLibraryView(LibraryShoulders, sample.Source);
        int section = SectionButtons.Update(sample.Source.LeftTrigger, sample.Source.RightTrigger, ControllerNavigation.CanChangeSection());
        if (section != 0) ControllerNavigation.ChangeSection(section);
        PresentGuest(StateChord.Consuming ? sample.Source with { Start = false, Back = false } : sample.Source, held: true);
        Edge(ref _south, sample.Source.South, () =>
        {
            if (ControllerNavigation.PlayPadMovesFocus())
                ControllerNavigation.Activate();
        });
        Edge(ref _east, sample.Source.East, () =>
        {
            if (ControllerNavigation.PlayPadMovesFocus())
                ControllerNavigation.Back();
        });
        Edge(ref _guide, sample.Guide, () => ControllerNavigation.TogglePlayOptions());
        if (StateChord.Consuming)
        {
            _librarySelectPending = false;
            _select = sample.Source.Back;
        }
        else if (library)
        {
            // Wait for View to be released so pressing it first can still form the chord.
            if (sample.Source.Back && !_select)
                _librarySelectPending = true;
            if (!sample.Source.Back && _librarySelectPending)
            {
                _librarySelectPending = false;
                ControllerNavigation.ToggleAppOptions();
            }
            _select = sample.Source.Back;
        }
        else
        {
            _librarySelectPending = false;
            Edge(ref _select, sample.Source.Back, () => ControllerNavigation.ToggleAppOptions());
        }
        Steer(sample.Source);
        Repeat();
    }

    static void Edge(ref bool was, bool down, Action action)
    {
        var pressed = down && !was;
        was = down;
        if (pressed)
            action();
    }

    static void Steer(XboxPadSource source)
    {
        var x = (source.Right ? 1 : 0) - (source.Left ? 1 : 0);
        var y = (source.Down ? 1 : 0) - (source.Up ? 1 : 0);
        if (x != 0 || y != 0)
        {
            if (Math.Abs(x) > Math.Abs(y))
                Publish(x > 0 ? 1 : -1, horizontal: true);
            else
                Publish(y > 0 ? 1 : -1, horizontal: false);
            return;
        }
        var threshold = _stickEngaged ? Release : Engage;
        var ax = MathF.Abs(source.LeftX);
        var ay = MathF.Abs(source.LeftY);
        var direction = 0;
        var horizontal = false;
        if (ax >= threshold || ay >= threshold)
        {
            if (ax > ay)
            {
                horizontal = true;
                direction = source.LeftX > 0 ? 1 : -1;
            }
            else
            {
                direction = source.LeftY > 0 ? -1 : 1;
            }
        }
        _stickEngaged = direction != 0;
        Publish(direction, horizontal);
    }

    static void Publish(int direction, bool horizontal)
    {
        var changed = direction != _heldDirection || horizontal != _heldHorizontal;
        if (!changed)
            return;
        _heldDirection = direction;
        _heldHorizontal = horizontal;
        _heldSince=DateTime.UtcNow;
        _nextRepeat = _heldSince.AddMilliseconds(420);
        if (direction == 0 || !ControllerNavigation.PlayPadMovesFocus())
            return;
        ControllerNavigation.Move(direction, horizontal);
    }

    static void Repeat()
    {
        if (!ControllerNavigation.PlayPadMovesFocus())
            return;
        if (_heldDirection == 0 || DateTime.UtcNow < _nextRepeat)
            return;
        _nextRepeat = DateTime.UtcNow.AddMilliseconds(ControllerNavigation.RepeatInterval(_heldHorizontal,(DateTime.UtcNow-_heldSince).TotalMilliseconds));
        ControllerNavigation.Move(_heldDirection, _heldHorizontal);
    }

    static Sample Read()
    {
        _stateTogether = false;
        _stateAnyHeld = false;
        var winrt = TryWinRt(out var source);
        // WinRT can enumerate an Xbox pad yet return an idle reading while
        // XInput still reports its real buttons (including Guide).
        var xinput = PollXInput(out var xSource, out var guide);
        if (winrt)
            return new Sample(true, XboxPadSource.Merge(source,xSource), guide);
        if (xinput)
            return new Sample(true, xSource, guide);
        return default;
    }

    static bool TryWinRt(out XboxPadSource source)
    {
        source = default;
        if (!_winrt)
            return false;
        try
        {
            var pads = Gamepad.Gamepads;
            if (pads is null || pads.Count == 0)
                return false;
            foreach (var pad in pads)
            {
                var physical = FromReading(pad.GetCurrentReading());
                _stateTogether |= physical.Start && physical.Back;
                _stateAnyHeld |= physical.Start || physical.Back;
                source = XboxPadSource.Merge(source, physical);
            }
            return true;
        }
        catch (Exception)
        {
            _winrt = false;
            return false;
        }
    }

    // Empty XInput slots are slow to query, so only the slots that answered last
    // time are read every tick. A full scan runs every couple of seconds.
    static bool PollXInput(out XboxPadSource source, out bool guide)
    {
        source = default;
        guide = false;
        if (!_xinput)
            return false;
        var scan = DateTime.UtcNow >= _nextScan;
        if (scan)
            _nextScan = DateTime.UtcNow.AddSeconds(2);
        var found = false;
        try
        {
            for (var i = 0; i < Live.Length; i++)
            {
                if (!scan && !Live[i])
                    continue;
                var result = Query((uint)i, out var state);
                if (result != 0)
                {
                    if (scan)
                        Live[i] = false;
                    continue;
                }
                Live[i] = true;
                found = true;
                if ((state.Gamepad.Buttons & Guide) != 0 && _stateEx is not null)
                    guide = true;
                // WinRT can expose a pad while omitting its Menu/View sample.
                // Always inspect the physical XInput chord, even when WinRT
                // supplies the guest axes/buttons.
                var physical = FromXInput(state.Gamepad);
                _stateTogether |= physical.Start && physical.Back;
                _stateAnyHeld |= physical.Start || physical.Back;
                source = XboxPadSource.Merge(source, physical);
            }
        }
        catch (DllNotFoundException)
        {
            _xinput = false;
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            _xinput = false;
            return false;
        }
        return found;
    }

    static uint Query(uint index, out XInputState state)
    {
        var extended = _stateEx;
        if (extended is not null)
            return extended(index, out state);
        return XInputGetState(index, out state);
    }

    static XboxPadSource FromReading(GamepadReading reading)
    {
        var buttons = reading.Buttons;
        return XboxPadMap.Windows(
            a: Has(buttons, GamepadButtons.A),
            b: Has(buttons, GamepadButtons.B),
            x: Has(buttons, GamepadButtons.X),
            y: Has(buttons, GamepadButtons.Y),
            leftShoulder: Has(buttons, GamepadButtons.LeftShoulder),
            rightShoulder: Has(buttons, GamepadButtons.RightShoulder),
            leftTrigger: Unit(reading.LeftTrigger),
            rightTrigger: Unit(reading.RightTrigger),
            view: Has(buttons, GamepadButtons.View),
            menu: Has(buttons, GamepadButtons.Menu),
            leftX: Axis(reading.LeftThumbstickX),
            leftY: Axis(reading.LeftThumbstickY),
            rightX: Axis(reading.RightThumbstickX),
            rightY: Axis(reading.RightThumbstickY),
            up: Has(buttons, GamepadButtons.DPadUp),
            down: Has(buttons, GamepadButtons.DPadDown),
            left: Has(buttons, GamepadButtons.DPadLeft),
            right: Has(buttons, GamepadButtons.DPadRight),
            leftStick: Has(buttons, GamepadButtons.LeftThumbstick),
            rightStick: Has(buttons, GamepadButtons.RightThumbstick));
    }

    static bool Has(GamepadButtons buttons, GamepadButtons flag) => (buttons & flag) != 0;

    static XboxPadSource FromXInput(XInputGamepad pad) => XboxPadMap.Windows(
        a: Bit(pad.Buttons, 0x1000),
        b: Bit(pad.Buttons, 0x2000),
        x: Bit(pad.Buttons, 0x4000),
        y: Bit(pad.Buttons, 0x8000),
        leftShoulder: Bit(pad.Buttons, 0x0100),
        rightShoulder: Bit(pad.Buttons, 0x0200),
        leftTrigger: Trigger(pad.LeftTrigger),
        rightTrigger: Trigger(pad.RightTrigger),
        view: Bit(pad.Buttons, 0x0020),
        menu: Bit(pad.Buttons, 0x0010),
        leftX: Thumb(pad.LeftX, 7849f),
        leftY: Thumb(pad.LeftY, 7849f),
        rightX: Thumb(pad.RightX, 8689f),
        rightY: Thumb(pad.RightY, 8689f),
        up: Bit(pad.Buttons, 0x0001),
        down: Bit(pad.Buttons, 0x0002),
        left: Bit(pad.Buttons, 0x0004),
        right: Bit(pad.Buttons, 0x0008),
        leftStick: Bit(pad.Buttons, 0x0040),
        rightStick: Bit(pad.Buttons, 0x0080));

    static bool Bit(ushort buttons, int flag) => (buttons & flag) != 0;

    static float Thumb(short value, float deadUnits)
    {
        var span = value < 0 ? 32768f : 32767f;
        var axis = value / span;
        var dead = deadUnits / 32767f;
        var mag = MathF.Abs(axis);
        if (mag <= dead)
            return 0;
        var scaled = (mag - dead) / (1f - dead);
        if (scaled > 1f)
            scaled = 1f;
        return MathF.CopySign(scaled, axis);
    }

    static float Trigger(byte value)
    {
        const float dead = 30f;
        if (value <= dead)
            return 0;
        var scaled = (value - dead) / (255f - dead);
        return scaled > 1f ? 1f : scaled;
    }

    static float Unit(double value)
    {
        if (double.IsNaN(value) || value <= 0)
            return 0;
        if (value >= 1)
            return 1;
        return (float)value;
    }

    static float Axis(double value)
    {
        if (double.IsNaN(value))
            return 0;
        if (value >= 1)
            return 1;
        if (value <= -1)
            return -1;
        return (float)value;
    }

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
        else if (engine is { } linked && EmulatorChoice.UsesLibretro(linked))
            EmulatorSession.PresentLibretroPad(linked, held && !panel ? source : default);
        else if (engine is EmulatorEngine.Pcsx2 or EmulatorEngine.ArmsX2)
            Ps2PadMap.Present(held ? source : default, panel);
    }

    static void LoadGuide()
    {
        if (!NativeLibrary.TryLoad("xinput1_4.dll", out var module))
            return;
        var proc = GetProcAddress(module, (IntPtr)100);
        if (proc == IntPtr.Zero)
            return;
        _stateEx = Marshal.GetDelegateForFunctionPointer<StateFn>(proc);
    }

    [DllImport("xinput1_4.dll")]
    static extern uint XInputGetState(uint userIndex, out XInputState state);

    [DllImport("kernel32", SetLastError = true)]
    static extern IntPtr GetProcAddress(IntPtr module, IntPtr name);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate uint StateFn(uint userIndex, out XInputState state);

    [StructLayout(LayoutKind.Sequential)]
    struct XInputGamepad
    {
        public ushort Buttons;
        public byte LeftTrigger;
        public byte RightTrigger;
        public short LeftX;
        public short LeftY;
        public short RightX;
        public short RightY;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct XInputState
    {
        public uint Packet;
        public XInputGamepad Gamepad;
    }

    readonly struct Sample
    {
        public Sample(bool connected, XboxPadSource source, bool guide)
        {
            Connected = connected;
            Source = source;
            Guide = guide;
        }

        public bool Connected { get; }
        public XboxPadSource Source { get; }
        public bool Guide { get; }
    }
}
