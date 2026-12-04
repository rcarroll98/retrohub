namespace RetroHub.Sync.Tests;

public sealed class XboxPadMapTests
{
    [Fact]
    public void Face_and_dpad_bits_match_the_virtual_xbox_pad()
    {
        var state = XboxPadMap.Map(new XboxPadSource
        {
            South = true,
            East = true,
            West = true,
            North = true,
            Back = true,
            Start = true,
            LeftStick = true,
            RightStick = true,
            LeftShoulder = true,
            RightShoulder = true,
            Up = true,
            Down = true,
            Left = true,
            Right = true
        }, panelOwnsPad: false);

        Assert.True(state.Down(XboxPadMap.South));
        Assert.True(state.Down(XboxPadMap.East));
        Assert.True(state.Down(XboxPadMap.West));
        Assert.True(state.Down(XboxPadMap.North));
        Assert.True(state.Down(XboxPadMap.Back));
        Assert.True(state.Down(XboxPadMap.Start));
        Assert.True(state.Down(XboxPadMap.LeftStick));
        Assert.True(state.Down(XboxPadMap.RightStick));
        Assert.True(state.Down(XboxPadMap.LeftShoulder));
        Assert.True(state.Down(XboxPadMap.RightShoulder));
        Assert.True(state.Down(XboxPadMap.DpadUp));
        Assert.True(state.Down(XboxPadMap.DpadDown));
        Assert.True(state.Down(XboxPadMap.DpadLeft));
        Assert.True(state.Down(XboxPadMap.DpadRight));
        Assert.False(state.Down(XboxPadMap.Guide));
    }

    [Fact]
    public void Resting_pad_is_connected_without_the_home_button()
    {
        var state = XboxPadMap.Map(new XboxPadSource(), panelOwnsPad: false);

        Assert.Equal(0, state.Buttons);
        Assert.Equal(0, state.LeftX);
        Assert.Equal(0, state.LeftY);
        Assert.Equal(short.MinValue, state.LeftTrigger);
        Assert.Equal(short.MinValue, state.RightTrigger);
        Assert.Equal(0, XboxPadMap.GuestTrigger(state.LeftTrigger));
        Assert.False(state.Down(XboxPadMap.Guide));
    }

    [Fact]
    public void Stick_up_is_positive_on_the_guest_and_a_full_trigger_is_pressed()
    {
        var state = XboxPadMap.Map(new XboxPadSource
        {
            LeftY = 1f,
            LeftX = 1f,
            RightY = -1f,
            LeftTrigger = 1f,
            RightTrigger = 0f
        }, panelOwnsPad: false);

        Assert.Equal(short.MaxValue, state.LeftX);
        Assert.True(XboxPadMap.GuestStickY(state.LeftY) > 20000);
        Assert.True(XboxPadMap.GuestStickY(state.RightY) < -20000);
        Assert.Equal(255, XboxPadMap.GuestTrigger(state.LeftTrigger));
        Assert.Equal(0, XboxPadMap.GuestTrigger(state.RightTrigger));
    }

    [Fact]
    public void Open_overlay_keeps_panel_inputs_off_the_guest_pad()
    {
        var state = XboxPadMap.Map(new XboxPadSource
        {
            South = true,
            East = true,
            West = true,
            Up = true,
            LeftX = 1f,
            LeftY = 1f,
            RightX = 1f,
            RightY = 1f,
            LeftShoulder = true,
            LeftTrigger = 1f
        }, panelOwnsPad: true);

        Assert.False(state.Down(XboxPadMap.South));
        Assert.False(state.Down(XboxPadMap.East));
        Assert.False(state.Down(XboxPadMap.DpadUp));
        Assert.Equal(0, state.LeftX);
        Assert.Equal(0, state.LeftY);
        Assert.True(state.Down(XboxPadMap.West));
        Assert.True(state.Down(XboxPadMap.LeftShoulder));
        Assert.Equal(short.MaxValue, state.RightX);
        Assert.Equal(255, XboxPadMap.GuestTrigger(state.LeftTrigger));
    }

    [Fact]
    public void DualSense_shaped_state_becomes_xbox_face_shoulders_triggers_start_and_back()
    {
        var state = XboxPadMap.Map(XboxPadMap.DualSense(
            cross: true,
            circle: true,
            square: true,
            triangle: true,
            l1: true,
            r1: true,
            l2: 1f,
            r2: 1f,
            share: true,
            options: true,
            leftX: 1f,
            leftY: 1f,
            rightX: -1f,
            rightY: -1f,
            up: true,
            down: true,
            left: true,
            right: true,
            l3: true,
            r3: true), panelOwnsPad: false);

        Assert.True(state.Down(XboxPadMap.South));
        Assert.True(state.Down(XboxPadMap.East));
        Assert.True(state.Down(XboxPadMap.West));
        Assert.True(state.Down(XboxPadMap.North));
        Assert.True(state.Down(XboxPadMap.LeftShoulder));
        Assert.True(state.Down(XboxPadMap.RightShoulder));
        Assert.True(state.Down(XboxPadMap.Back));
        Assert.True(state.Down(XboxPadMap.Start));
        Assert.True(state.Down(XboxPadMap.DpadUp));
        Assert.True(state.Down(XboxPadMap.DpadDown));
        Assert.True(state.Down(XboxPadMap.DpadLeft));
        Assert.True(state.Down(XboxPadMap.DpadRight));
        Assert.True(state.Down(XboxPadMap.LeftStick));
        Assert.True(state.Down(XboxPadMap.RightStick));
        Assert.False(state.Down(XboxPadMap.Guide));
        Assert.Equal(short.MaxValue, state.LeftX);
        Assert.Equal((short)-32767, state.RightX);
        Assert.True(XboxPadMap.GuestStickY(state.LeftY) > 20000);
        Assert.True(XboxPadMap.GuestStickY(state.RightY) < -20000);
        Assert.Equal(255, XboxPadMap.GuestTrigger(state.LeftTrigger));
        Assert.Equal(255, XboxPadMap.GuestTrigger(state.RightTrigger));
    }

    [Fact]
    public void Windows_layout_puts_a_on_south_view_on_back_and_keeps_stick_up_positive()
    {
        var source = XboxPadMap.Windows(
            a: true,
            b: true,
            x: true,
            y: true,
            view: true,
            menu: true,
            leftY: 1f,
            leftTrigger: 1f);

        Assert.True(source.South);
        Assert.True(source.East);
        Assert.True(source.West);
        Assert.True(source.North);
        Assert.True(source.Back);
        Assert.True(source.Start);
        Assert.False(source.Left);
        Assert.Equal(1f, source.LeftY);
        Assert.Equal(1f, source.LeftTrigger);
    }

    [Fact]
    public void Focus_stays_with_the_game_until_the_overlay_is_open()
    {
        Assert.False(XboxPadMap.PadMovesFocus(onPlayPage: true, optionsOpen: false));
        Assert.True(XboxPadMap.PadMovesFocus(onPlayPage: true, optionsOpen: true));
        Assert.True(XboxPadMap.PadMovesFocus(onPlayPage: false, optionsOpen: false));
    }
}
