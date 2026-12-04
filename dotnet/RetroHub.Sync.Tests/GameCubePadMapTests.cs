namespace RetroHub.Sync.Tests;

public sealed class GameCubePadMapTests
{
    [Fact]
    public void DualSense_shaped_state_becomes_gamecube_start_a_b_main_stick_and_c_stick()
    {
        var state = GameCubePadMap.Map(XboxPadMap.DualSense(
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
            rightY: 1f,
            up: true,
            down: true,
            left: true,
            right: true,
            l3: true,
            r3: true), panelOwnsPad: false);

        Assert.True(state.Connected);
        Assert.True(state.Down(GameCubePadMap.Start));
        Assert.True(state.Down(GameCubePadMap.A));
        Assert.True(state.Down(GameCubePadMap.B));
        Assert.True(state.Down(GameCubePadMap.X));
        Assert.True(state.Down(GameCubePadMap.Y));
        Assert.True(state.Down(GameCubePadMap.Z));
        Assert.True(state.Down(GameCubePadMap.L));
        Assert.True(state.Down(GameCubePadMap.R));
        Assert.True(state.Down(GameCubePadMap.DpadUp));
        Assert.True(state.Down(GameCubePadMap.DpadDown));
        Assert.True(state.Down(GameCubePadMap.DpadLeft));
        Assert.True(state.Down(GameCubePadMap.DpadRight));
        Assert.Equal(255, state.StickX);
        Assert.Equal(255, state.StickY);
        Assert.Equal(1, state.SubstickX);
        Assert.Equal(255, state.SubstickY);
        Assert.Equal(255, state.TriggerLeft);
        Assert.Equal(255, state.TriggerRight);
        Assert.Equal(
            GameCubePadMap.Start | GameCubePadMap.A | GameCubePadMap.B | GameCubePadMap.X | GameCubePadMap.Y
            | GameCubePadMap.Z | GameCubePadMap.L | GameCubePadMap.R
            | GameCubePadMap.DpadUp | GameCubePadMap.DpadDown | GameCubePadMap.DpadLeft | GameCubePadMap.DpadRight,
            state.Buttons);
    }

    [Fact]
    public void Resting_pad_is_centered_and_start_is_up()
    {
        var state = GameCubePadMap.Map(XboxPadMap.DualSense(), panelOwnsPad: false);

        Assert.True(state.Connected);
        Assert.False(state.Down(GameCubePadMap.Start));
        Assert.Equal(0, state.Buttons);
        Assert.Equal(GameCubePadMap.Center, state.StickX);
        Assert.Equal(GameCubePadMap.Center, state.StickY);
        Assert.Equal(GameCubePadMap.Center, state.SubstickX);
        Assert.Equal(GameCubePadMap.Center, state.SubstickY);
        Assert.Equal(0, state.TriggerLeft);
        Assert.Equal(0, state.TriggerRight);
    }

    [Fact]
    public void Shoulder_is_the_click_and_a_half_trigger_stays_analog()
    {
        var state = GameCubePadMap.Map(XboxPadMap.DualSense(l2: 0.5f, r1: true), panelOwnsPad: false);

        Assert.False(state.Down(GameCubePadMap.L));
        Assert.Equal(GameCubePadMap.Trigger(0.5f), state.TriggerLeft);
        Assert.NotEqual(0, state.TriggerLeft);
        Assert.NotEqual(255, state.TriggerLeft);
        Assert.True(state.Down(GameCubePadMap.R));
        Assert.Equal(255, state.TriggerRight);
    }

    [Fact]
    public void Open_overlay_keeps_panel_inputs_off_the_gamecube_pad()
    {
        var state = GameCubePadMap.Map(XboxPadMap.DualSense(
            cross: true,
            circle: true,
            square: true,
            options: true,
            share: true,
            up: true,
            leftX: 1f,
            leftY: 1f,
            rightX: 1f,
            rightY: -1f,
            l1: true), panelOwnsPad: true);

        Assert.False(state.Down(GameCubePadMap.A));
        Assert.False(state.Down(GameCubePadMap.B));
        Assert.False(state.Down(GameCubePadMap.DpadUp));
        Assert.Equal(GameCubePadMap.Center, state.StickX);
        Assert.Equal(GameCubePadMap.Center, state.StickY);
        Assert.True(state.Down(GameCubePadMap.X));
        Assert.True(state.Down(GameCubePadMap.Start));
        Assert.True(state.Down(GameCubePadMap.Z));
        Assert.True(state.Down(GameCubePadMap.L));
        Assert.Equal(255, state.SubstickX);
        Assert.Equal(1, state.SubstickY);
        Assert.Equal(255, state.TriggerLeft);
    }
}
