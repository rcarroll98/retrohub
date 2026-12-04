namespace RetroHub.App;

static partial class SystemFolderPicker
{
    private static async partial Task<PickedFolder?> PickPlatformAsync(string? initialDirectory)
    {
        _ = initialDirectory;
        var activity = Microsoft.Maui.ApplicationModel.Platform.CurrentActivity as MainActivity
            ?? throw new InvalidOperationException("The folder picker is not available.");
        var uri = await activity.PickFolderAsync();
        if (uri is null)
            return null;
        var path = uri.ToString();
        return string.IsNullOrWhiteSpace(path) ? null : new PickedFolder(path, null);
    }

    public static partial string? BeginAccess(string? bookmark, string? path) => path;

    public static partial void ScopeMachineFolder(string? bookmark)
    {
        _ = bookmark;
    }
}
