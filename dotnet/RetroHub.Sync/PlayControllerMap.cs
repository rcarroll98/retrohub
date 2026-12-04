namespace RetroHub.Sync;

public enum PlayEastAction
{
    LeavePage,
    ExitFullscreen,
    DismissOptions,
    ShowOptions
}

// PlayStation button and east-button policy for the play page. The Mac
// GameController binding has no GCExtendedGamepad.ButtonHome property, so the
// app calls the documented buttonHome selector (GCInputButtonHome).
public static class PlayControllerMap
{
    public const string HomeSelector = "buttonHome";

    public static bool IsHomeButton(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return false;
        if (string.Equals(name, HomeSelector, StringComparison.Ordinal))
            return true;
        if (string.Equals(name, "GCInputButtonHome", StringComparison.Ordinal))
            return true;
        return string.Equals(name, "Button Home", StringComparison.Ordinal);
    }

    public static bool HomePressTogglesOptions(bool pressed) => pressed;

    public static PlayEastAction East(bool optionsOpen, bool fullscreen, bool keepFullscreen = false)
    {
        if (optionsOpen)
            return PlayEastAction.DismissOptions;
        if (fullscreen)
            return keepFullscreen ? PlayEastAction.ShowOptions : PlayEastAction.ExitFullscreen;
        return PlayEastAction.LeavePage;
    }
}
