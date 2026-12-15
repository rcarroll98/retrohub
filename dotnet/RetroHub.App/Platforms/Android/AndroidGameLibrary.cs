using Android.Provider;
using Microsoft.Win32.SafeHandles;
using RetroHub.Sync;
using System.Security.Cryptography;

namespace RetroHub.App;

static class AndroidGameLibrary
{
    static Android.Content.ContentResolver Resolver => Android.App.Application.Context.ContentResolver
        ?? throw new IOException("Android document storage is unavailable.");
    public static void Configure(FileStore files)
    {
        files.IsProviderFileAvailable = source =>
        {
            try
            {
                using var cursor = Resolver.Query(Android.Net.Uri.Parse(source.Path)!,
                    [DocumentsContract.Document.ColumnSize, DocumentsContract.Document.ColumnLastModified], null, null, null);
                return cursor?.MoveToFirst() == true && cursor.GetLong(0) == source.Length && (cursor.IsNull(1) ? 0 : cursor.GetLong(1)) == source.ModifiedTicks;
            }
            catch (Exception ex) when (ex is Java.Lang.RuntimeException or Java.IO.IOException or IOException) { return false; }
        };
        files.OpenProviderFile = source => Open(source.Path);
    }
    internal static Stream Open(string uri) => Open(uri, 1024 * 1024);

    internal static Stream Open(string uri, int bufferSize)
    {
        using var descriptor = Resolver.OpenFileDescriptor(Android.Net.Uri.Parse(uri)!, "r")
            ?? throw new IOException("Cannot open selected game file.");
        int fd = descriptor.DetachFd();
        var handle = new SafeFileHandle((IntPtr)fd, true);
        try { return new FileStream(handle, FileAccess.Read, bufferSize); }
        catch { handle.Dispose(); throw; }
    }

    public static void Scan(Catalog catalog, IReadOnlyList<ConsoleRoot> roots)
    {
        foreach (var root in roots.Where(r => r.Directory.StartsWith("content://", StringComparison.OrdinalIgnoreCase)))
        {
            var tree = Android.Net.Uri.Parse(root.Directory)!;
            HashSet<string> seen = []; int count = 0;
            void Walk(string id, int depth, string? system)
            {
                if (depth > 32 || !seen.Add(id)) return;
                var children = DocumentsContract.BuildChildDocumentsUriUsingTree(tree, id)!;
                using var cursor = Resolver.Query(children,
                    [DocumentsContract.Document.ColumnDocumentId, DocumentsContract.Document.ColumnDisplayName,
                     DocumentsContract.Document.ColumnMimeType, DocumentsContract.Document.ColumnSize, DocumentsContract.Document.ColumnLastModified], null, null, null)
                    ?? throw new IOException("Cannot read this game folder. Choose it again to renew access.");
                while (cursor.MoveToNext())
                {
                    if (++count > 100000) throw new IOException("The folder contains too many entries.");
                    string child = cursor.GetString(0)!, name = cursor.GetString(1)!;
                    if (cursor.GetString(2) == DocumentsContract.Document.MimeTypeDir) { Walk(child, depth + 1, system ?? ConsoleFolders.SystemFromName(name)); continue; }
                    if (!FolderLibrary.IsPlayable(name)) continue;
                    if (system is null && depth > 0) continue;
                    string assignedSystem = system ?? EmulatorChoice.SystemForFile(name);
                    string uri = DocumentsContract.BuildDocumentUriUsingTree(tree, child)!.ToString()!;
                    long size = cursor.IsNull(3) ? -1 : cursor.GetLong(3), modified = cursor.IsNull(4) ? 0 : cursor.GetLong(4);
                    if (size < 0) throw new IOException("The provider must report game file sizes.");
                    var existing = catalog.GameLocations().FirstOrDefault(g => g.SourcePath == uri);
                    if (existing is not null)
                    {
                        if (existing.SystemName != assignedSystem) catalog.SetSystemAndSource(existing.Id, assignedSystem, uri);
                        var cached = catalog.IndexedFile(existing.RomHash);
                        if (modified != 0 && cached?.Length == size && cached.ModifiedTicks == modified) continue;
                    }
                    using var input = Open(uri);
                    string hash = Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();
                    using var current = Resolver.Query(Android.Net.Uri.Parse(uri)!,
                        [DocumentsContract.Document.ColumnSize, DocumentsContract.Document.ColumnLastModified], null, null, null);
                    if (current?.MoveToFirst() != true || current.GetLong(0) != size || (current.IsNull(1) ? 0 : current.GetLong(1)) != modified)
                        throw new IOException("The game changed while indexing. Scan the folder again.");
                    var game = existing ?? catalog.GameLocations().FirstOrDefault(g => g.RomHash == hash);
                    string gameId = game?.Id ?? catalog.AddFolderGame(Path.GetFileNameWithoutExtension(name), assignedSystem, uri, size);
                    catalog.IndexGameFile(gameId, new(hash, uri, size, modified, name));
                }
            }
            Walk(DocumentsContract.GetTreeDocumentId(tree)!, 0, root.SystemName == "auto" ? null : root.SystemName);
        }
    }
}
