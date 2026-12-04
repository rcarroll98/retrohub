namespace RetroHub.Sync;

// One GameCube controller, already mapped from GCController. Sticks are the
// GameCube bytes: 128 is center, 255 is full up or full right. Triggers are
// 0..255. The PlayStation button is not a field here.
public readonly struct GameCubePadState
{
    public bool Connected { get; init; }
    public ushort Buttons { get; init; }
    public byte StickX { get; init; }
    public byte StickY { get; init; }
    public byte SubstickX { get; init; }
    public byte SubstickY { get; init; }
    public byte TriggerLeft { get; init; }
    public byte TriggerRight { get; init; }

    public bool Down(ushort button) => (Buttons & button) != 0;
}

// Dolphin's GameCube pad on port 1. Options is Start, which is the button the
// title screen waits for. Share is the shoulder Z. Cross is A and Circle is B.
// L1 and R1 are the digital clicks; L2 and R2 are the analog triggers. A full
// squeeze also clicks, the same way the real trigger does at the end of its
// travel. Stick Y stays positive upward. The PlayStation button stays off
// this pad.
public static class GameCubePadMap
{
    public const byte Center = 128;
    public const ushort DpadLeft = 0x0001;
    public const ushort DpadRight = 0x0002;
    public const ushort DpadDown = 0x0004;
    public const ushort DpadUp = 0x0008;
    public const ushort Z = 0x0010;
    public const ushort R = 0x0020;
    public const ushort L = 0x0040;
    public const ushort A = 0x0100;
    public const ushort B = 0x0200;
    public const ushort X = 0x0400;
    public const ushort Y = 0x0800;
    public const ushort Start = 0x1000;

    public static GameCubePadState Disconnected() => new()
    {
        StickX = Center,
        StickY = Center,
        SubstickX = Center,
        SubstickY = Center
    };

    public static GameCubePadState Map(in XboxPadSource source, bool panelOwnsPad)
    {
        var a = source.South;
        var b = source.East;
        var up = source.Up;
        var down = source.Down;
        var left = source.Left;
        var right = source.Right;
        var leftX = source.LeftX;
        var leftY = source.LeftY;
        if (panelOwnsPad)
        {
            a = false;
            b = false;
            up = false;
            down = false;
            left = false;
            right = false;
            leftX = 0;
            leftY = 0;
        }
        var triggerLeft = Trigger(source.LeftTrigger);
        var triggerRight = Trigger(source.RightTrigger);
        if (source.LeftShoulder)
            triggerLeft = 255;
        if (source.RightShoulder)
            triggerRight = 255;
        ushort buttons = 0;
        buttons = Bit(buttons, A, a);
        buttons = Bit(buttons, B, b);
        buttons = Bit(buttons, X, source.West);
        buttons = Bit(buttons, Y, source.North);
        buttons = Bit(buttons, Z, source.Back);
        buttons = Bit(buttons, Start, source.Start);
        buttons = Bit(buttons, L, source.LeftShoulder || triggerLeft == 255);
        buttons = Bit(buttons, R, source.RightShoulder || triggerRight == 255);
        buttons = Bit(buttons, DpadUp, up);
        buttons = Bit(buttons, DpadDown, down);
        buttons = Bit(buttons, DpadLeft, left);
        buttons = Bit(buttons, DpadRight, right);
        return new GameCubePadState
        {
            Connected = true,
            Buttons = buttons,
            StickX = Stick(leftX),
            StickY = Stick(leftY),
            SubstickX = Stick(source.RightX),
            SubstickY = Stick(source.RightY),
            TriggerLeft = triggerLeft,
            TriggerRight = triggerRight
        };
    }

    public static void Present(in GameCubePadState state)
    {
        if (!EmuLibrary.IsLoaded)
            return;
        try
        {
            EmuLibrary.PresentGameCubePad(
                state.Connected ? 1 : 0,
                state.Buttons,
                state.StickX,
                state.StickY,
                state.SubstickX,
                state.SubstickY,
                state.TriggerLeft,
                state.TriggerRight);
        }
        catch (DllNotFoundException)
        {
        }
        catch (EntryPointNotFoundException)
        {
        }
    }

    public static byte Stick(float value)
    {
        if (float.IsNaN(value))
            return Center;
        if (value > 1f)
            value = 1f;
        if (value < -1f)
            value = -1f;
        var scaled = (int)MathF.Round(value * 127f) + Center;
        if (scaled < 0)
            scaled = 0;
        if (scaled > 255)
            scaled = 255;
        return (byte)scaled;
    }

    public static byte Trigger(float value)
    {
        if (float.IsNaN(value) || value <= 0f)
            return 0;
        if (value > 1f)
            value = 1f;
        var scaled = (int)MathF.Round(value * 255f);
        if (scaled < 0)
            scaled = 0;
        if (scaled > 255)
            scaled = 255;
        return (byte)scaled;
    }

    static ushort Bit(ushort buttons, ushort bit, bool down) => down ? (ushort)(buttons | bit) : buttons;
}
