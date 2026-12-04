namespace RetroHub.Sync.Tests;

public sealed class SectionTriggerTests
{
    [Fact]
    public void Analog_noise_and_holding_do_not_repeat_and_release_rearms()
    {
        var input = new SectionTriggers();
        Assert.Equal(0, input.Update(0, .5f, true));
        Assert.Equal(1, input.Update(0, .8f, true));
        foreach (float value in new[] { 1f, .6f, .4f, .8f, 1f }) Assert.Equal(0, input.Update(0, value, true));
        Assert.Equal(0, input.Update(0, .2f, true));
        Assert.Equal(1, input.Update(0, 1, true));
        input.Update(0, 0, true);
        Assert.Equal(-1, input.Update(1, 0, true));
    }

    [Fact]
    public void Gameplay_hold_does_not_change_sections_when_returning_to_library()
    {
        var input = new SectionTriggers();
        Assert.Equal(0, input.Update(0, 1, false));
        Assert.Equal(0, input.Update(0, 1, true));
        input.Update(0, 0, true);
        Assert.Equal(1, input.Update(0, 1, true));
    }

    [Fact]
    public void Both_triggers_cancel_and_digital_buttons_switch_once()
    {
        var input = new SectionTriggers();
        Assert.Equal(0, input.Update(1, 1, true));
        Assert.Equal(0, input.Update(1, 0, true));
        input.Update(0, 0, true);
        Assert.Equal(-1, input.Update(1, 0, true));
        Assert.Equal(0, input.Update(1, 0, true));
        input.Reset(); Assert.Equal(1, input.Update(0, 1, true));
    }

    [Fact]
    public void Library_console_peer_discover_cycle_wraps_in_both_directions()
    {
        int page = 0;
        page = SectionTriggers.Next(page, 1); Assert.Equal(1, page);
        page = SectionTriggers.Next(page, 1); Assert.Equal(2, page);
        page = SectionTriggers.Next(page, 1); Assert.Equal(3, page);
        page = SectionTriggers.Next(page, 1); Assert.Equal(0, page);
        page = SectionTriggers.Next(page, -1); Assert.Equal(3, page);
        page = SectionTriggers.Next(page, -1); Assert.Equal(2, page);
        page = SectionTriggers.Next(page, -1); Assert.Equal(1, page);
        page = SectionTriggers.Next(page, -1); Assert.Equal(0, page);
    }
}
