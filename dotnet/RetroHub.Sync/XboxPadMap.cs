namespace RetroHub.Sync;

// One physical pad, already read from GCController. Floats are the Apple
// ranges: sticks -1..1 with Y positive upward, triggers 0..1.
public readonly struct XboxPadSource
{
    public bool South { get; init; }
    public bool East { get; init; }
    public bool West { get; init; }
    public bool North { get; init; }
    public bool Back { get; init; }
    public bool Start { get; init; }
    public bool LeftStick { get; init; }
    public bool RightStick { get; init; }
    public bool LeftShoulder { get; init; }
    public bool RightShoulder { get; init; }
    public bool Up { get; init; }
    public bool Down { get; init; }
    public bool Left { get; init; }
    public bool Right { get; init; }
    public float LeftX { get; init; }
    public float LeftY { get; init; }
    public float RightX { get; init; }
    public float RightY { get; init; }
    public float LeftTrigger { get; init; }
    public float RightTrigger { get; init; }

    public static XboxPadSource Merge(XboxPadSource left, XboxPadSource right) => new()
    {
        South = left.South || right.South,
        East = left.East || right.East,
        West = left.West || right.West,
        North = left.North || right.North,
        Back = left.Back || right.Back,
        Start = left.Start || right.Start,
        LeftStick = left.LeftStick || right.LeftStick,
        RightStick = left.RightStick || right.RightStick,
        LeftShoulder = left.LeftShoulder || right.LeftShoulder,
        RightShoulder = left.RightShoulder || right.RightShoulder,
        Up = left.Up || right.Up,
        Down = left.Down || right.Down,
        Left = left.Left || right.Left,
        Right = left.Right || right.Right,
        LeftX = Stronger(left.LeftX, right.LeftX),
        LeftY = Stronger(left.LeftY, right.LeftY),
        RightX = Stronger(left.RightX, right.RightX),
        RightY = Stronger(left.RightY, right.RightY),
        LeftTrigger = MathF.Max(left.LeftTrigger, right.LeftTrigger),
        RightTrigger = MathF.Max(left.RightTrigger, right.RightTrigger)
    };

    static float Stronger(float left, float right) => MathF.Abs(left) >= MathF.Abs(right) ? left : right;
}

// Raw virtual-joystick state. Button bits and axes are the indices SDL assigns
// when a virtual gamepad advertises every standard control.
public readonly struct XboxPadState
{
    public ushort Buttons { get; init; }
    public short LeftX { get; init; }
    public short LeftY { get; init; }
    public short RightX { get; init; }
    public short RightY { get; init; }
    public short LeftTrigger { get; init; }
    public short RightTrigger { get; init; }

    public bool Down(int button) => (Buttons & (1 << button)) != 0;
}

// xemu only binds a USB pad for a gamepad SDL has opened. These indices match
// that virtual device: South is Xbox A, East is Xbox B. Stick Y is stored the
// SDL way (positive down) because xemu then inverts it, so the guest sees
// positive as up. Triggers rest at -32768 so SDL reports them released.
// The PlayStation button is not a bit here. The pad is connected without it.
public static class XboxPadMap
{
    public const int South = 0;
    public const int East = 1;
    public const int West = 2;
    public const int North = 3;
    public const int Back = 4;
    public const int Guide = 5;
    public const int Start = 6;
    public const int LeftStick = 7;
    public const int RightStick = 8;
    public const int LeftShoulder = 9;
    public const int RightShoulder = 10;
    public const int DpadUp = 11;
    public const int DpadDown = 12;
    public const int DpadLeft = 13;
    public const int DpadRight = 14;

    public static bool PadMovesFocus(bool onPlayPage, bool optionsOpen) => !onPlayPage || optionsOpen;

    // GameController's extended profile already uses positions: Cross is South,
    // Circle is East, Square is West, Triangle is North. Share is the left
    // center button and Options is the right one. The PlayStation button is
    // not a field here.
    public static XboxPadSource DualSense(
        bool cross = false,
        bool circle = false,
        bool square = false,
        bool triangle = false,
        bool l1 = false,
        bool r1 = false,
        float l2 = 0f,
        float r2 = 0f,
        bool share = false,
        bool options = false,
        float leftX = 0f,
        float leftY = 0f,
        float rightX = 0f,
        float rightY = 0f,
        bool up = false,
        bool down = false,
        bool left = false,
        bool right = false,
        bool l3 = false,
        bool r3 = false) => new()
    {
        South = cross,
        East = circle,
        West = square,
        North = triangle,
        LeftShoulder = l1,
        RightShoulder = r1,
        LeftTrigger = l2,
        RightTrigger = r2,
        Back = share,
        Start = options,
        LeftX = leftX,
        LeftY = leftY,
        RightX = rightX,
        RightY = rightY,
        Up = up,
        Down = down,
        Left = left,
        Right = right,
        LeftStick = l3,
        RightStick = r3
    };

    // Windows.Gaming.Input and XInput use Xbox positions. A is South, B is East,
    // X is West, Y is North. View is the left center button and Menu is the right
    // one. Stick Y is positive upward, the same range GameController reports.
    public static XboxPadSource Windows(
        bool a = false,
        bool b = false,
        bool x = false,
        bool y = false,
        bool leftShoulder = false,
        bool rightShoulder = false,
        float leftTrigger = 0f,
        float rightTrigger = 0f,
        bool view = false,
        bool menu = false,
        float leftX = 0f,
        float leftY = 0f,
        float rightX = 0f,
        float rightY = 0f,
        bool up = false,
        bool down = false,
        bool left = false,
        bool right = false,
        bool leftStick = false,
        bool rightStick = false) => DualSense(
            cross: a,
            circle: b,
            square: x,
            triangle: y,
            l1: leftShoulder,
            r1: rightShoulder,
            l2: leftTrigger,
            r2: rightTrigger,
            share: view,
            options: menu,
            leftX: leftX,
            leftY: leftY,
            rightX: rightX,
            rightY: rightY,
            up: up,
            down: down,
            left: left,
            right: right,
            l3: leftStick,
            r3: rightStick);

    public static XboxPadState Map(in XboxPadSource source, bool panelOwnsPad)
    {
        var south = source.South;
        var east = source.East;
        var up = source.Up;
        var down = source.Down;
        var left = source.Left;
        var right = source.Right;
        var leftX = source.LeftX;
        var leftY = source.LeftY;
        if (panelOwnsPad)
        {
            south = false;
            east = false;
            up = false;
            down = false;
            left = false;
            right = false;
            leftX = 0;
            leftY = 0;
        }
        ushort buttons = 0;
        buttons = Bit(buttons, South, south);
        buttons = Bit(buttons, East, east);
        buttons = Bit(buttons, West, source.West);
        buttons = Bit(buttons, North, source.North);
        buttons = Bit(buttons, Back, source.Back);
        buttons = Bit(buttons, Start, source.Start);
        buttons = Bit(buttons, LeftStick, source.LeftStick);
        buttons = Bit(buttons, RightStick, source.RightStick);
        buttons = Bit(buttons, LeftShoulder, source.LeftShoulder);
        buttons = Bit(buttons, RightShoulder, source.RightShoulder);
        buttons = Bit(buttons, DpadUp, up);
        buttons = Bit(buttons, DpadDown, down);
        buttons = Bit(buttons, DpadLeft, left);
        buttons = Bit(buttons, DpadRight, right);
        return new XboxPadState
        {
            Buttons = buttons,
            LeftX = Stick(leftX),
            LeftY = StickY(leftY),
            RightX = Stick(source.RightX),
            RightY = StickY(source.RightY),
            LeftTrigger = Trigger(source.LeftTrigger),
            RightTrigger = Trigger(source.RightTrigger)
        };
    }

    // xemu's default map applies `-1 - axis` to stick Y.
    public static short GuestStickY(short sdlAxis) => unchecked((short)(-1 - sdlAxis));

    // SDL spreads a resting-at-minimum trigger across 0..32767, then xemu
    // keeps the top 8 bits for the Xbox analog button.
    public static int GuestTrigger(short rawAxis)
    {
        var span = short.MaxValue - (double)short.MinValue;
        var normalized = (rawAxis - (double)short.MinValue) / span;
        if (normalized < 0)
            normalized = 0;
        if (normalized > 1)
            normalized = 1;
        return ((int)(normalized * short.MaxValue)) >> 7;
    }

    public static void Present(in XboxPadState state)
    {
        if (!EmuLibrary.IsLoaded)
            return;
        try
        {
            EmuLibrary.PresentXboxPad(state.Buttons, state.LeftX, state.LeftY, state.RightX, state.RightY, state.LeftTrigger, state.RightTrigger);
        }
        catch (DllNotFoundException)
        {
        }
        catch (EntryPointNotFoundException)
        {
        }
    }

    static ushort Bit(ushort buttons, int index, bool down) => down ? (ushort)(buttons | (1 << index)) : buttons;

    public static short Stick(float value)
    {
        if (float.IsNaN(value))
            return 0;
        if (value > 1f)
            value = 1f;
        if (value < -1f)
            value = -1f;
        var scaled = (int)MathF.Round(value * 32767f);
        if (scaled > short.MaxValue)
            scaled = short.MaxValue;
        if (scaled < short.MinValue)
            scaled = short.MinValue;
        return (short)scaled;
    }

    public static short StickY(float upPositive)
    {
        var axis = Stick(upPositive);
        if (axis == short.MinValue)
            return short.MaxValue;
        return (short)-axis;
    }

    public static short Trigger(float value)
    {
        if (float.IsNaN(value) || value < 0f)
            value = 0f;
        if (value > 1f)
            value = 1f;
        var scaled = (int)MathF.Round(value * 65535f) - 32768;
        if (scaled > short.MaxValue)
            scaled = short.MaxValue;
        if (scaled < short.MinValue)
            scaled = short.MinValue;
        return (short)scaled;
    }
}
