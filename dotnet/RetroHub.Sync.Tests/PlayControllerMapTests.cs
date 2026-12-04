namespace RetroHub.Sync.Tests;

public sealed class PlayControllerMapTests
{
    [Fact]
    public void PlayStation_home_button_toggles_the_options_overlay()
    {
        Assert.True(PlayControllerMap.IsHomeButton(PlayControllerMap.HomeSelector));
        Assert.True(PlayControllerMap.IsHomeButton("GCInputButtonHome"));
        Assert.True(PlayControllerMap.IsHomeButton("Button Home"));
        Assert.False(PlayControllerMap.IsHomeButton("buttonMenu"));
        Assert.False(PlayControllerMap.IsHomeButton("Escape"));
        Assert.True(PlayControllerMap.HomePressTogglesOptions(pressed: true));
        Assert.False(PlayControllerMap.HomePressTogglesOptions(pressed: false));
    }

    [Fact]
    public void East_closes_options_before_leaving_fullscreen()
    {
        Assert.Equal(PlayEastAction.DismissOptions, PlayControllerMap.East(optionsOpen: true, fullscreen: false));
        Assert.Equal(PlayEastAction.DismissOptions, PlayControllerMap.East(optionsOpen: true, fullscreen: true));
        Assert.Equal(PlayEastAction.ExitFullscreen, PlayControllerMap.East(optionsOpen: false, fullscreen: true));
        Assert.Equal(PlayEastAction.LeavePage, PlayControllerMap.East(optionsOpen: false, fullscreen: false));
    }

    [Fact]
    public void Android_back_preserves_fullscreen_when_closing_and_reopening_options()
    {
        Assert.Equal(PlayEastAction.DismissOptions,PlayControllerMap.East(true,true,true));
        Assert.Equal(PlayEastAction.ShowOptions,PlayControllerMap.East(false,true,true));
        Assert.Equal(PlayEastAction.DismissOptions,PlayControllerMap.East(true,false,true));
        Assert.Equal(PlayEastAction.LeavePage,PlayControllerMap.East(false,false,true));
    }
}
