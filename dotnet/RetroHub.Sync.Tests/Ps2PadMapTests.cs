namespace RetroHub.Sync.Tests;

public sealed class Ps2PadMapTests
{
    [Fact]
    public void Dualshock_bind_indices_match_face_buttons_triggers_and_sticks()
    {
        var sample = Ps2PadMap.Map(new XboxPadSource { South = true, North = true, Start = true,
            LeftTrigger = 0.4f, RightTrigger = 0.7f, LeftX = -0.5f, LeftY = 0.8f,
            RightX = 0.6f, RightY = -0.3f, RightStick = true }, false);
        Assert.Equal(26, sample.Length);
        Assert.Equal(1, sample[4]); // triangle
        Assert.Equal(1, sample[6]); // cross
        Assert.Equal(1, sample[9]); // start
        Assert.Equal(0.4f, sample[11]);
        Assert.Equal(0.7f, sample[13]);
        Assert.Equal(1, sample[15]);
        Assert.Equal(0.8f, sample[18]);
        Assert.Equal(0.5f, sample[21]);
        Assert.Equal(0.6f, sample[23]);
        Assert.Equal(0.3f, sample[24]);
        Assert.Equal(0, sample[19]);
    }

    [Fact]
    public void Options_neutralize_every_bind_and_invalid_axes_cannot_reach_native_code()
    {
        var source = new XboxPadSource { Start = true, West = true, LeftX = float.NaN, RightTrigger = float.PositiveInfinity };
        Assert.All(Ps2PadMap.Map(source, true), x => Assert.Equal(0, x));
        Assert.All(Ps2PadMap.Map(source, false), x => Assert.True(float.IsFinite(x) && x >= 0 && x <= 1));
    }
}
