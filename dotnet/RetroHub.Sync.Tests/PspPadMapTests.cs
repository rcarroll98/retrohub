namespace RetroHub.Sync.Tests;

public sealed class PspPadMapTests
{
    [Fact]
    public void DualSense_shaped_state_becomes_psp_cross_circle_square_triangle_start_and_select()
    {
        var state = PspPadMap.Map(XboxPadMap.DualSense(
            cross: true,
            circle: true,
            square: true,
            triangle: true,
            l1: true,
            r1: true,
            share: true,
            options: true,
            up: true,
            down: true,
            left: true,
            right: true,
            leftX: 0.25f,
            leftY: 0.25f,
            rightX: -1f,
            rightY: 0.5f), panelOwnsPad: false);

        Assert.Equal(0x4000u, PspPadMap.Cross);
        Assert.True(state.Down(PspPadMap.Cross));
        Assert.True(state.Down(PspPadMap.Circle));
        Assert.True(state.Down(PspPadMap.Square));
        Assert.True(state.Down(PspPadMap.Triangle));
        Assert.True(state.Down(PspPadMap.Start));
        Assert.True(state.Down(PspPadMap.Select));
        Assert.True(state.Down(PspPadMap.L));
        Assert.True(state.Down(PspPadMap.R));
        Assert.True(state.Down(PspPadMap.Up));
        Assert.True(state.Down(PspPadMap.Down));
        Assert.True(state.Down(PspPadMap.Left));
        Assert.True(state.Down(PspPadMap.Right));
        Assert.False(state.Down(PspPadMap.Home));
        Assert.Equal(
            PspPadMap.Cross | PspPadMap.Circle | PspPadMap.Square | PspPadMap.Triangle
            | PspPadMap.Start | PspPadMap.Select | PspPadMap.L | PspPadMap.R
            | PspPadMap.Up | PspPadMap.Down | PspPadMap.Left | PspPadMap.Right,
            state.Buttons);
        Assert.Equal(0.25f, state.LeftX);
        Assert.Equal(0.25f, state.LeftY);
        Assert.Equal(-1f, state.RightX);
        Assert.Equal(0.5f, state.RightY);
    }

    [Fact]
    public void Left_stick_holds_the_dpad_and_stays_on_the_analog_stick()
    {
        var state = PspPadMap.Map(XboxPadMap.DualSense(leftX: -1f, leftY: 1f, rightX: 1f, rightY: 1f), panelOwnsPad: false);

        Assert.True(state.Down(PspPadMap.Up));
        Assert.True(state.Down(PspPadMap.Left));
        Assert.False(state.Down(PspPadMap.Down));
        Assert.False(state.Down(PspPadMap.Right));
        Assert.Equal(-1f, state.LeftX);
        Assert.Equal(1f, state.LeftY);
        Assert.Equal(1f, state.RightX);
        Assert.Equal(1f, state.RightY);
        Assert.Equal(0u, state.Buttons & PspPadMap.Home);
    }

    [Fact]
    public void A_light_stick_stays_analog_without_pressing_the_dpad()
    {
        var state = PspPadMap.Map(XboxPadMap.DualSense(leftX: 0.49f, leftY: -0.49f), panelOwnsPad: false);

        Assert.Equal(0u, state.Buttons);
        Assert.Equal(0.49f, state.LeftX);
        Assert.Equal(-0.49f, state.LeftY);
    }

    [Fact]
    public void Open_overlay_keeps_cross_circle_dpad_and_left_stick_off_the_psp_pad()
    {
        var state = PspPadMap.Map(XboxPadMap.DualSense(
            cross: true,
            circle: true,
            square: true,
            triangle: true,
            share: true,
            options: true,
            l1: true,
            up: true,
            leftY: 1f,
            rightY: -1f), panelOwnsPad: true);

        Assert.False(state.Down(PspPadMap.Cross));
        Assert.False(state.Down(PspPadMap.Circle));
        Assert.False(state.Down(PspPadMap.Up));
        Assert.False(state.Down(PspPadMap.Down));
        Assert.Equal(0f, state.LeftX);
        Assert.Equal(0f, state.LeftY);
        Assert.True(state.Down(PspPadMap.Square));
        Assert.True(state.Down(PspPadMap.Triangle));
        Assert.True(state.Down(PspPadMap.Select));
        Assert.True(state.Down(PspPadMap.Start));
        Assert.True(state.Down(PspPadMap.L));
        Assert.Equal(-1f, state.RightY);
        Assert.False(state.Down(PspPadMap.Home));
    }
}
