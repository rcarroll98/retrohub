using Foundation;
using UIKit;
using UniformTypeIdentifiers;

namespace RetroHub.App;

static partial class SystemFolderPicker
{
    static UIDocumentPickerViewController? _picker;
    static DirectoryPickerDelegate? _delegate;
    static readonly List<NSUrl> _kept = new();

    private static partial Task<PickedFolder?> PickPlatformAsync(string? initialDirectory)
    {
        var tcs = new TaskCompletionSource<PickedFolder?>();
        MainThread.BeginInvokeOnMainThread(() =>
        {
            try
            {
                Present(initialDirectory, tcs);
            }
            catch (Exception ex)
            {
                _picker = null;
                _delegate = null;
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }

    public static partial string? BeginAccess(string? bookmark, string? path)
    {
        if (string.IsNullOrWhiteSpace(bookmark))
            return path;
        try
        {
            using var data = NSData.FromArray(Convert.FromBase64String(bookmark));
            var url = NSUrl.FromBookmarkData(
                data,
                NSUrlBookmarkResolutionOptions.WithSecurityScope,
                null,
                out _,
                out var error);
            if (url is null || error is not null)
                return path;
            Keep(url);
            return string.IsNullOrEmpty(url.Path) ? path : url.Path;
        }
        catch (Exception)
        {
            return path;
        }
    }

    static void Present(string? initialDirectory, TaskCompletionSource<PickedFolder?> tcs)
    {
        var picker = new UIDocumentPickerViewController([UTTypes.Folder], false)
        {
            AllowsMultipleSelection = false
        };
        if (!string.IsNullOrWhiteSpace(initialDirectory))
        {
            try
            {
                picker.DirectoryUrl = NSUrl.FromFilename(initialDirectory);
            }
            catch (Exception)
            {
            }
        }
        var del = new DirectoryPickerDelegate(
            urls => Finish(tcs, urls is { Length: > 0 } ? urls[0] : null),
            () => Finish(tcs, null));
        picker.Delegate = del;
        _picker = picker;
        _delegate = del;
        var host = Microsoft.Maui.ApplicationModel.Platform.GetCurrentUIViewController()
            ?? throw new InvalidOperationException("The folder picker is not available.");
        host.PresentViewController(picker, true, null);
    }

    static void Finish(TaskCompletionSource<PickedFolder?> tcs, NSUrl? url)
    {
        try
        {
            tcs.TrySetResult(FromUrl(url));
        }
        catch (Exception ex)
        {
            tcs.TrySetException(ex);
        }
        finally
        {
            _picker = null;
            _delegate = null;
        }
    }

    static PickedFolder? FromUrl(NSUrl? url)
    {
        if (url is null)
            return null;
        Keep(url);
        var path = url.Path;
        if (string.IsNullOrEmpty(path))
            return null;
        if (!url.HasDirectoryPath)
        {
            path = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(path))
                return null;
            return new PickedFolder(path, null);
        }
        return new PickedFolder(path, Bookmark(url));
    }

    static bool Keep(NSUrl url)
    {
        if (!url.StartAccessingSecurityScopedResource())
            return false;
        lock (_kept)
            _kept.Add(url);
        return true;
    }

    // The bookmark is the folder the document picker returned. Starting
    // access on that URL covers the BIOS file, boot ROM, and disk image
    // inside it. A parent the user did not pick is outside this bookmark.
    public static partial void ScopeMachineFolder(string? bookmark)
    {
        if (string.IsNullOrWhiteSpace(bookmark))
            return;
        try
        {
            using var data = NSData.FromArray(Convert.FromBase64String(bookmark));
            var url = NSUrl.FromBookmarkData(
                data,
                NSUrlBookmarkResolutionOptions.WithSecurityScope,
                null,
                out _,
                out var error);
            if (url is null || error is not null || string.IsNullOrEmpty(url.Path))
            {
                Console.Error.WriteLine("xemu: machine folder not scoped");
                return;
            }
            if (!Keep(url) && !CanReadDirectory(url.Path))
            {
                Console.Error.WriteLine("xemu: machine folder not scoped");
                return;
            }
            Console.Error.WriteLine("xemu: machine folder: " + url.Path);
        }
        catch (Exception)
        {
            Console.Error.WriteLine("xemu: machine folder not scoped");
        }
    }

    static bool CanReadDirectory(string path)
    {
        try
        {
            return Directory.Exists(path);
        }
        catch (Exception)
        {
            return false;
        }
    }

    static string? Bookmark(NSUrl url)
    {
        try
        {
            using var data = url.CreateBookmarkData(NSUrlBookmarkCreationOptions.WithSecurityScope, null, null, out var error);
            if (data is null || error is not null)
                return null;
            return Convert.ToBase64String(data.ToArray());
        }
        catch (Exception)
        {
            return null;
        }
    }

    sealed class DirectoryPickerDelegate : UIDocumentPickerDelegate
    {
        readonly Action<NSUrl[]?> _picked;
        readonly Action _cancelled;

        public DirectoryPickerDelegate(Action<NSUrl[]?> picked, Action cancelled)
        {
            _picked = picked;
            _cancelled = cancelled;
        }

        public override void DidPickDocument(UIDocumentPickerViewController controller, NSUrl[] urls) => _picked(urls);

        public override void WasCancelled(UIDocumentPickerViewController controller) => _cancelled();
    }
}
