using Android.Provider;

namespace RetroHub.App;

static class AndroidBiosImport
{
    public static async Task<PickedFolder> ImportAsync(string uri)
    {
        var tree = Android.Net.Uri.Parse(uri) ?? throw new IOException("Invalid BIOS folder.");
        var resolver = Android.App.Application.Context.ContentResolver ?? throw new IOException("Storage is unavailable.");
        var root = Path.Combine(FileSystem.Current.AppDataDirectory, "bios-imports");
        Directory.CreateDirectory(root);
        var destination = Path.Combine(root, Guid.NewGuid().ToString("N"));
        var pending = destination + ".partial";
        Directory.CreateDirectory(pending);
        long total = 0;
        int count = 0;
        async Task Copy(string documentId, string target, int depth)
        {
            if (depth > 16) throw new IOException("The selected BIOS folder has too many nested folders.");
            var children = DocumentsContract.BuildChildDocumentsUriUsingTree(tree, documentId)!;
            using var cursor = resolver.Query(children,
                [DocumentsContract.Document.ColumnDocumentId, DocumentsContract.Document.ColumnDisplayName,
                 DocumentsContract.Document.ColumnMimeType], null, null, null)
                ?? throw new IOException("Cannot read the selected BIOS folder.");
            while (cursor.MoveToNext())
            {
                if (++count > 4096) throw new IOException("Select the BIOS folder only; it contains too many entries.");
                var id = cursor.GetString(0)!;
                var name = cursor.GetString(1)!;
                if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.IndexOfAny(['/', '\\', '\0']) >= 0)
                    throw new IOException("The provider returned an unsafe file name.");
                var path = Path.Combine(target, name);
                if (File.Exists(path) || Directory.Exists(path)) throw new IOException("Duplicate BIOS file name: " + name);
                if (cursor.GetString(2) == DocumentsContract.Document.MimeTypeDir)
                {
                    Directory.CreateDirectory(path);
                    await Copy(id, path, depth + 1);
                    continue;
                }
                var fileUri = DocumentsContract.BuildDocumentUriUsingTree(tree, id)!;
                using var input = resolver.OpenInputStream(fileUri) ?? throw new IOException("Cannot read " + name);
                await using var output = File.Create(path);
                var buffer = new byte[65536];
                int read;
                while ((read = await input.ReadAsync(buffer)) > 0)
                {
                    total += read;
                    if (total > 512L * 1024 * 1024) throw new IOException("Select only BIOS files (maximum 512 MB).");
                    await output.WriteAsync(buffer.AsMemory(0, read));
                }
            }
        }
        try
        {
            await Copy(DocumentsContract.GetTreeDocumentId(tree)!, pending, 0);
            if (total == 0) throw new IOException("The BIOS folder contains no readable files.");
            Directory.Move(pending, destination);
            return new(destination, uri);
        }
        catch
        {
            // This unique directory was created by this import, under our
            // private root. Never delete or modify the provider's source tree.
            Directory.Delete(pending, true);
            throw;
        }
    }
}
