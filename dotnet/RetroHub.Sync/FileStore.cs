using System.Runtime.InteropServices;

namespace RetroHub.Sync;

public sealed class FileStore
{
    private readonly string _root;
    private int _reads;
    public Func<string, IndexedGameFile?>? FindIndexedFile { get; set; }
    public Func<IndexedGameFile, bool>? IsProviderFileAvailable { get; set; }
    public Func<IndexedGameFile, Stream>? OpenProviderFile { get; set; }

    public FileStore(string root)
    {
        _root = root;
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(PartialDirectory);
    }

    public int Reads => _reads;
    private string PartialDirectory => Path.Combine(_root, "partial");

    public bool Contains(string hash) => Identifiers.IsSha256(hash) && ReadPath(hash) is not null;
    public bool HasStoredContent(string hash)=>Identifiers.IsSha256(hash)&&File.Exists(PathFor(hash));

    public long Length(string hash)
    {
        string path = ReadPath(hash) ?? throw new FileNotFoundException("Game file unavailable.");
        return path.StartsWith("content://", StringComparison.OrdinalIgnoreCase)
            ? FindIndexedFile!(hash)!.Length : new FileInfo(path).Length;
    }

    private string? ReadPath(string hash)
    {
        if (File.Exists(PathFor(hash))) return PathFor(hash);
        var source = FindIndexedFile?.Invoke(hash);
        if (source is null) return null;
        if (source.Path.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
            return IsProviderFileAvailable?.Invoke(source) == true ? source.Path : null;
        try
        {
            var info = new FileInfo(source.Path);
            return info.Exists && info.Length == source.Length && info.LastWriteTimeUtc.Ticks == source.ModifiedTicks ? source.Path : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public IReadOnlyList<string> Hashes() =>
        Directory.GetFiles(_root).Select(Path.GetFileName).Where(Identifiers.IsSha256).Select(name => name!).ToList();

    public string Import(Stream input)
    {
        var incoming = Path.Combine(_root, "incoming-" + Guid.NewGuid().ToString("N"));
        string hash;
        using (var output = File.Create(incoming))
        using (var sha = SHA256.Create())
        {
            var buffer = new byte[81920];
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                sha.TransformBlock(buffer, 0, read, null, 0);
                output.Write(buffer, 0, read);
            }
            sha.TransformFinalBlock([], 0, 0);
            hash = Convert.ToHexString(sha.Hash!).ToLowerInvariant();
        }
        CommitIncoming(incoming, hash);
        return hash;
    }

    public Stream Open(string hash)
    {
        if (!Contains(hash))
            throw new FileNotFoundException("The game file is not on this device.", hash);
        string path = ReadPath(hash)!;
        if (path.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
            return OpenProviderFile?.Invoke(FindIndexedFile!(hash)!) ?? throw new IOException("Document provider is unavailable.");
        return File.OpenRead(path);
    }

    public string LinkForPlay(string hash, string fileName)
    {
        if (!Contains(hash))
            throw new FileNotFoundException("The game file is not on this device.", hash);
        if (!File.Exists(PathFor(hash)))
        {
            string external = ReadPath(hash)!;
            if (!external.StartsWith("content://", StringComparison.OrdinalIgnoreCase)) return external;
            using var input = Open(hash);
            if (Import(input) != hash) throw new IOException("The game changed since it was indexed. Scan the folder again.");
        }
        var directory = Path.Combine(_root, "play");
        Directory.CreateDirectory(directory);
        var destination = Path.Combine(directory, Sanitize(fileName));
        var source = PathFor(hash);
        if (File.Exists(destination))
        {
            if (new FileInfo(destination).Length == new FileInfo(source).Length)
                return destination;
            File.Delete(destination);
        }
        if (!TryHardLink(destination, source))
            File.Copy(source, destination, true);
        return destination;
    }

    public string Import(ReadOnlySpan<byte> data)
    {
        var hash = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
        var incoming = Path.Combine(_root, "incoming-" + Guid.NewGuid().ToString("N"));
        File.WriteAllBytes(incoming, data.ToArray());
        CommitIncoming(incoming, hash);
        return hash;
    }

    public void Read(string hash, long offset, byte[] destination)
    {
        Interlocked.Increment(ref _reads);
        using var stream = Open(hash);
        if (stream.CanSeek) stream.Position = offset;
        else
        {
            byte[] skip = new byte[65536];
            for (long remaining = offset; remaining > 0;)
            {
                int count = stream.Read(skip, 0, (int)Math.Min(skip.Length, remaining));
                if (count == 0) throw new EndOfStreamException();
                remaining -= count;
            }
        }
        var read = 0;
        while (read < destination.Length)
        {
            var n = stream.Read(destination, read, destination.Length - read);
            if (n == 0) throw new EndOfStreamException();
            read += n;
        }
    }

    public string PartialPath(string hash)
    {
        if (!Identifiers.IsSha256(hash)) throw new ArgumentException("A content hash must be 64 hex characters.", nameof(hash));
        return Path.Combine(PartialDirectory, hash);
    }

    public void CommitPartial(string hash)
    {
        var partial = PartialPath(hash);
        var finalPath = PathFor(hash);
        if (File.Exists(finalPath)) File.Delete(partial);
        else File.Move(partial, finalPath);
    }

    internal void PlaceUnchecked(string hash, byte[] content)
    {
        if (!Identifiers.IsSha256(hash)) throw new ArgumentException("A content hash must be 64 hex characters.", nameof(hash));
        File.WriteAllBytes(PathFor(hash), content);
    }

    internal void SeedPartial(string hash, byte[] content) => File.WriteAllBytes(PartialPath(hash), content);

    private void CommitIncoming(string incoming, string hash)
    {
        var finalPath = PathFor(hash);
        if (File.Exists(finalPath)) File.Delete(incoming);
        else File.Move(incoming, finalPath);
    }

    private static bool TryHardLink(string destination, string source)
    {
        if (OperatingSystem.IsWindows())
            return CreateHardLinkW(destination, source, IntPtr.Zero);
        return link(source, destination) == 0;
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLinkW(string newFileName, string existingFileName, IntPtr securityAttributes);

    [DllImport("libc", SetLastError = true)]
    private static extern int link(string oldPath, string newPath);

    private static string Sanitize(string fileName)
    {
        var name = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(name))
            name = "game.bin";
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(name.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
        return safe.Length == 0 ? "game.bin" : safe;
    }

    private string PathFor(string hash)
    {
        if (!Identifiers.IsSha256(hash)) throw new ArgumentException("A content hash must be 64 hex characters.", nameof(hash));
        return Path.Combine(_root, hash);
    }
}

public static class Identifiers
{
    public static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(static c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    public static bool IsId(string? value) =>
        value is { Length: > 0 and <= 80 } && value.All(static c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-');

    public static bool IsDnsName(string? value) =>
        value is { Length: > 0 and <= 253 } && value.All(static c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '-');
}
