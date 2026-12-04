namespace RetroHub.Sync;

// Button bits match PPSSPP's sceCtrl.h. Cross is the X on the memory-stick
// "X Proceed" prompt. The PlayStation button is not a bit here.
public readonly struct PspPadState
{
    public uint Buttons { get; init; }
    public float LeftX { get; init; }
    public float LeftY { get; init; }
    public float RightX { get; init; }
    public float RightY { get; init; }

    public bool Down(uint button) => (Buttons & button) != 0;
}

// The hosted PPSSPP core has no focused SDL window, so it never sees the
// DualSense. This is the PSP pad written into sceCtrl. Sticks use the Apple
// range, -1..1 with Y positive upward, which __CtrlSetAnalogXY already expects.
// A left stick past StickEngagesDpad also holds the D-pad, because some prompts
// only read the digital pad. The PlayStation button stays off this pad.
public static class PspPadMap
{
    public const uint Select = 0x0001;
    public const uint Start = 0x0008;
    public const uint Up = 0x0010;
    public const uint Right = 0x0020;
    public const uint Down = 0x0040;
    public const uint Left = 0x0080;
    public const uint L = 0x0100;
    public const uint R = 0x0200;
    public const uint Triangle = 0x1000;
    public const uint Circle = 0x2000;
    public const uint Cross = 0x4000;
    public const uint Square = 0x8000;
    public const uint Home = 0x00010000;
    public const float StickEngagesDpad = 0.5f;

    public static PspPadState Map(in XboxPadSource source, bool panelOwnsPad)
    {
        var cross = source.South;
        var circle = source.East;
        var up = source.Up;
        var down = source.Down;
        var left = source.Left;
        var right = source.Right;
        var leftX = Axis(source.LeftX);
        var leftY = Axis(source.LeftY);
        if (panelOwnsPad)
        {
            cross = false;
            circle = false;
            up = false;
            down = false;
            left = false;
            right = false;
            leftX = 0;
            leftY = 0;
        }
        if (leftY >= StickEngagesDpad)
            up = true;
        if (leftY <= -StickEngagesDpad)
            down = true;
        if (leftX >= StickEngagesDpad)
            right = true;
        if (leftX <= -StickEngagesDpad)
            left = true;
        uint buttons = 0;
        buttons = Bit(buttons, Cross, cross);
        buttons = Bit(buttons, Circle, circle);
        buttons = Bit(buttons, Square, source.West);
        buttons = Bit(buttons, Triangle, source.North);
        buttons = Bit(buttons, Select, source.Back);
        buttons = Bit(buttons, Start, source.Start);
        buttons = Bit(buttons, L, source.LeftShoulder);
        buttons = Bit(buttons, R, source.RightShoulder);
        buttons = Bit(buttons, Up, up);
        buttons = Bit(buttons, Down, down);
        buttons = Bit(buttons, Left, left);
        buttons = Bit(buttons, Right, right);
        return new PspPadState
        {
            Buttons = buttons,
            LeftX = leftX,
            LeftY = leftY,
            RightX = Axis(source.RightX),
            RightY = Axis(source.RightY)
        };
    }

    public static void Present(in PspPadState state)
    {
        if (!EmuLibrary.IsLoaded)
            return;
        try
        {
            EmuLibrary.PresentPspPad(state.Buttons, state.LeftX, state.LeftY, state.RightX, state.RightY);
        }
        catch (DllNotFoundException)
        {
        }
        catch (EntryPointNotFoundException)
        {
        }
    }

    static uint Bit(uint buttons, uint bit, bool down) => down ? buttons | bit : buttons;

    static float Axis(float value)
    {
        if (float.IsNaN(value))
            return 0;
        if (value > 1f)
            return 1f;
        if (value < -1f)
            return -1f;
        return value;
    }
}
