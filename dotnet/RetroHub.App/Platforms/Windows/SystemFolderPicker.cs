namespace RetroHub.App;

static partial class SystemFolderPicker
{
    private static async partial Task<PickedFolder?> PickPlatformAsync(string? initialDirectory)
    {
        _ = initialDirectory;
        var picker = new Windows.Storage.Pickers.FolderPicker
        {
            SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.ComputerFolder
        };
        picker.FileTypeFilter.Add("*");
        if (Application.Current?.Windows.FirstOrDefault()?.Handler?.PlatformView is Microsoft.UI.Xaml.Window window)
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        }
        var folder = await picker.PickSingleFolderAsync();
        if (folder?.Path is not { Length: > 0 } path)
            return null;
        return new PickedFolder(path, null);
    }

    public static partial string? BeginAccess(string? bookmark, string? path) => path;

    public static partial void ScopeMachineFolder(string? bookmark)
    {
        _ = bookmark;
    }
}
