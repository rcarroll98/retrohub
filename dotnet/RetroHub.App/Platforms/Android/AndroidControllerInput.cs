using Android.Hardware.Input;
using Android.Views;
using RetroHub.Sync;

namespace RetroHub.App;

sealed class AndroidControllerInput : Java.Lang.Object, InputManager.IInputDeviceListener
{
    private sealed class Pad
    {
        public XboxPadSource Source;
        public ControllerMenuChord Chord = new();
        public SectionTriggers LibraryShoulders = new();
        public bool Up, Down, Left, Right, L2, R2;
    }
    private readonly Dictionary<int, Pad> _pads = new();
    private int? _owner;
    private int _direction;
    private long _repeatAt;
    private long _heldSince;
    private bool _windowFocused;
    private readonly SectionTriggers _sectionTriggers = new();
    void SwitchSection(Pad pad)
    {
        ControllerNavigation.SwitchLibraryView(pad.LibraryShoulders, pad.Source);
        int direction = _sectionTriggers.Update(pad.Source.LeftTrigger, pad.Source.RightTrigger, ControllerNavigation.CanChangeSection());
        if (direction != 0) ControllerNavigation.ChangeSection(direction);
    }
    public void SetWindowFocus(bool focused)
    {
        _windowFocused = focused;
        Reset();
    }
    public void Pulse()
    {
        if (!_windowFocused) return;
        Publish();
        if (!ControllerNavigation.PlayPadMovesFocus() || _owner is not { } id || !_pads.TryGetValue(id, out var pad)) return;
        NavigateMenu(pad);
    }

    private void NavigateMenu(Pad pad)
    {
        if (!ControllerNavigation.PlayPadMovesFocus()) { _direction = 0; return; }
        var s = pad.Source;
        var x = s.Right ? 1 : s.Left ? -1 : s.LeftX;
        var y = s.Down ? 1 : s.Up ? -1 : -s.LeftY;
        var horizontal = Math.Abs(x) > Math.Abs(y);
        var axis = horizontal ? x : y;
        var direction = Math.Abs(axis) < 0.55f ? 0 : (axis > 0 ? 1 : -1) * (horizontal ? 2 : 1);
        var now = Environment.TickCount64;
        if (direction == 0) { _direction = 0; return; }
        if (_direction != direction || now >= _repeatAt)
        {
            if(_direction!=direction)_heldSince=now;
            ControllerNavigation.Move(direction > 0 ? 1 : -1, horizontal);
            _repeatAt = now + (_direction == direction ? ControllerNavigation.RepeatInterval(horizontal,now-_heldSince) : 420);
            _direction = direction;
        }
    }
    private Pad Device(int id)
    {
        if (!_pads.TryGetValue(id, out var pad)) _pads[id] = pad = new();
        return pad;
    }

    public bool Key(KeyEvent e)
    {
        if (!_windowFocused) return false;
        if(e.KeyCode==Keycode.ButtonSelect&&e.Action==KeyEventActions.Down&&e.RepeatCount==0&&ControllerNavigation.ToggleAppOptions()) return true;
        if (e.KeyCode == Keycode.ButtonMode)
        {
            if (e.Action == KeyEventActions.Down && e.RepeatCount == 0) ControllerNavigation.TogglePlayOptions();
            Publish();
            return true;
        }
        var pad = Device(e.DeviceId);
        var s = pad.Source;
        var down = e.Action == KeyEventActions.Down;
        switch (e.KeyCode)
        {
            case Keycode.ButtonA: s = s with { South = down }; break;
            case Keycode.ButtonB: s = s with { East = down }; break;
            case Keycode.ButtonX: s = s with { West = down }; break;
            case Keycode.ButtonY: s = s with { North = down }; break;
            case Keycode.ButtonStart: s = s with { Start = down }; break;
            case Keycode.ButtonSelect: s = s with { Back = down }; break;
            case Keycode.ButtonL1: s = s with { LeftShoulder = down }; break;
            case Keycode.ButtonR1: s = s with { RightShoulder = down }; break;
            case Keycode.ButtonL2: pad.L2 = down; s = s with { LeftTrigger = down ? 1 : 0 }; break;
            case Keycode.ButtonR2: pad.R2 = down; s = s with { RightTrigger = down ? 1 : 0 }; break;
            case Keycode.ButtonThumbl: s = s with { LeftStick = down }; break;
            case Keycode.ButtonThumbr: s = s with { RightStick = down }; break;
            case Keycode.DpadUp: pad.Up = down; s = s with { Up = down }; break;
            case Keycode.DpadRight: pad.Right = down; s = s with { Right = down }; break;
            case Keycode.DpadDown: pad.Down = down; s = s with { Down = down }; break;
            case Keycode.DpadLeft: pad.Left = down; s = s with { Left = down }; break;
            default: return false;
        }
        pad.Source = s;
        ClaimDevice(e.DeviceId, down && ControllerNavigation.PlayPadMovesFocus());
        if (_owner == e.DeviceId) SwitchSection(pad);
        if (pad.Chord.Update(s.Start, s.Back, ControllerNavigation.CanSavePlayState())) ControllerNavigation.OpenPlayOptions();
        var panel = ControllerNavigation.PlayPadMovesFocus();
        if (panel && down)
        {
            if (e.RepeatCount == 0 && e.KeyCode == Keycode.ButtonA) ControllerNavigation.Activate();
            else if (e.RepeatCount == 0 && e.KeyCode == Keycode.ButtonB) ControllerNavigation.Back();
        }
        if (_owner == e.DeviceId) NavigateMenu(pad);
        Publish();
        return true;
    }

    public bool Motion(MotionEvent e)
    {
        if (!_windowFocused) return false;
        if ((e.Source & InputSourceType.Joystick) != InputSourceType.Joystick || e.Action != MotionEventActions.Move) return false;
        var pad = Device(e.DeviceId);
        ClaimDevice(e.DeviceId);
        float Axis(Axis axis)
        {
            var value = e.GetAxisValue(axis);
            var flat = e.Device?.GetMotionRange(axis)?.Flat ?? 0.15f;
            return Math.Abs(value) <= Math.Max(flat, 0.12f) ? 0 : Math.Clamp(value, -1, 1);
        }
        var hx = Axis(Android.Views.Axis.HatX);
        var hy = Axis(Android.Views.Axis.HatY);
        float Trigger(Android.Views.Axis primary, Android.Views.Axis fallback)
        {
            var axis = e.Device?.GetMotionRange(primary) is not null ? primary : fallback;
            var range = e.Device?.GetMotionRange(axis);
            var value = e.GetAxisValue(axis);
            if (range is not null && range.Min < 0 && range.Max > range.Min)
                value = (value - range.Min) / (range.Max - range.Min);
            return Math.Clamp(value, 0, 1);
        }
        pad.Source = pad.Source with
        {
            LeftX = Axis(Android.Views.Axis.X), LeftY = -Axis(Android.Views.Axis.Y),
            RightX = Axis(e.Device?.GetMotionRange(Android.Views.Axis.Z) is not null ? Android.Views.Axis.Z : Android.Views.Axis.Rx),
            RightY = -Axis(e.Device?.GetMotionRange(Android.Views.Axis.Rz) is not null ? Android.Views.Axis.Rz : Android.Views.Axis.Ry),
            LeftTrigger = pad.L2 ? 1 : Trigger(Android.Views.Axis.Ltrigger, Android.Views.Axis.Brake),
            RightTrigger = pad.R2 ? 1 : Trigger(Android.Views.Axis.Rtrigger, Android.Views.Axis.Gas),
            Up = pad.Up || hy < -0.5f, Down = pad.Down || hy > 0.5f, Left = pad.Left || hx < -0.5f, Right = pad.Right || hx > 0.5f
        };
        var menuDirection = pad.Source.Up || pad.Source.Down || pad.Source.Left || pad.Source.Right
            || Math.Abs(pad.Source.LeftX) >= 0.55f || Math.Abs(pad.Source.LeftY) >= 0.55f
            || pad.Source.LeftTrigger >= .65f || pad.Source.RightTrigger >= .65f;
        ClaimDevice(e.DeviceId, menuDirection && ControllerNavigation.PlayPadMovesFocus());
        if (_owner == e.DeviceId) SwitchSection(pad);
        if (_owner == e.DeviceId) NavigateMenu(pad);
        Publish();
        return true;
    }

    private void ClaimDevice(int id, bool menuInteraction = false)
    {
        // Synthetic keyboard input must not strand a connected physical pad.
        if (_owner is null || (_owner < 0 && id >= 0) || menuInteraction)
        {
            if (_owner == id) return;
            _owner = id;
            _direction = 0;
            _sectionTriggers.Reset();
        }
    }

    private void Publish()
    {
        var pad = _owner is { } id && _pads.TryGetValue(id, out var found) ? found : null;
        var source = pad?.Source ?? default;
        if (pad?.Chord.Consuming == true) source = source with { Start = false, Back = false };
        var panel = ControllerNavigation.PlayPadMovesFocus();
        var engine = ControllerNavigation.PlayEngine();
        switch (engine)
        {
            case EmulatorEngine.SwanStation:
            case EmulatorEngine.Flycast:
            case EmulatorEngine.Cemu:
                EmulatorSession.PresentLibretroPad(engine.Value, panel ? default : source);
                break;
            case EmulatorEngine.Ppsspp:
                // The app menu owns every button while it is open.
                PspPadMap.Present(PspPadMap.Map(panel ? default : source, false));
                break;
            case EmulatorEngine.Xbox:
                XboxPadMap.Present(XboxPadMap.Map(source, panel));
                break;
            case EmulatorEngine.Dolphin:
                GameCubePadMap.Present(pad is null || panel ? GameCubePadMap.Disconnected() : GameCubePadMap.Map(source, false));
                break;
            case EmulatorEngine.ArmsX2:
                Ps2PadMap.Present(source, panel);
                break;
        }
    }

    public void Reset() { _pads.Clear(); _owner = null; _direction = 0; _sectionTriggers.Reset(); Publish(); }
    public void OnInputDeviceAdded(int deviceId) { }
    public void OnInputDeviceChanged(int deviceId) => OnInputDeviceRemoved(deviceId);
    public void OnInputDeviceRemoved(int deviceId)
    {
        _pads.Remove(deviceId);
        if (_owner == deviceId) { _owner = null; _sectionTriggers.Reset(); }
        Publish();
    }
}
