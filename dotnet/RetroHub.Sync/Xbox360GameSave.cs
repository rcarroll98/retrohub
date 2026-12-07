using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace RetroHub.Sync;

// Xenia's normal saves are extracted packages. A snapshot includes only the
// active title's saved-game packages and their headers, never the user's profile.
public sealed class Xbox360GameSave
{
    const string SavedGame = "00000001";
    const string HeaderArea = "Headers/" + SavedGame;
    const string Format = "retrohub-xbox360-save-v1/";
    const long Limit = 128L * 1024 * 1024;
    static readonly string[] Areas = [SavedGame, HeaderArea];
    static readonly DateTimeOffset ZipTimestamp = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    readonly string _folder;
    readonly string _contentRoot;
    readonly string _identityFolder;
    readonly string _prefix;
    readonly ulong _profile;
    readonly uint _title;
    readonly FileStore _files;
    readonly Catalog _catalog;
    readonly string _gameId;
    string TipFile => Path.Combine(_identityFolder, "tip");

    public Xbox360GameSave(string root, string title, string profile, FileStore files, Catalog catalog, string gameId,
        string? contentRoot = null)
    {
        if (title.Length != 8 || !uint.TryParse(title, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _title)
            || _title is 0 or uint.MaxValue || profile.Length != 16
            || !ulong.TryParse(profile, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _profile)
            || _profile is 0 or ulong.MaxValue)
            throw new InvalidDataException("An Xbox 360 title and signed-in profile are required to sync in-game saves.");

        string titleName = _title.ToString("X8");
        string profileName = _profile.ToString("X16");
        _contentRoot = Path.GetFullPath(contentRoot ?? Path.Combine(root, "content"));
        _folder = Path.Combine(_contentRoot, profileName, titleName);
        _identityFolder = Path.Combine(contentRoot is null ? Path.Combine(root, "save-sync")
            : Path.Combine(_contentRoot, ".retrohub-save-sync"), profileName, titleName);
        _prefix = Format + titleName + "/";
        _files = files;
        _catalog = catalog;
        _gameId = gameId;
    }

    public bool Capture()
    {
        var content = ReadLocal();
        if (content.Count == 0) return false;
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, true, Encoding.UTF8))
        {
            foreach (var (name, payload) in content.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                var entry = zip.CreateEntry(_prefix + name, CompressionLevel.Fastest);
                entry.LastWriteTime = ZipTimestamp;
                using var output = entry.Open();
                output.Write(payload);
            }
        }
        bytes.Position = 0;
        string hash = _files.Import(bytes);
        var local = File.Exists(TipFile) ? File.ReadAllText(TipFile) : null;
        var snapshots = _catalog.UnifiedSnapshots(_gameId);
        var localSnapshot = snapshots.FirstOrDefault(s => s.Id == local);
        if (localSnapshot is not null && (localSnapshot.ContentHash == hash
            || SnapshotMatches(localSnapshot.ContentHash, content))) return true;

        string? tip = _catalog.SingleTip(_gameId, includeMatchingGames: true);
        if (snapshots.Any(s => s.Id == tip && s.ContentHash == hash))
        {
            WriteTip(tip!);
            return true;
        }

        // A pre-existing save without a known parent is an independent branch.
        // Preserve it instead of allowing a peer's latest snapshot to replace it.
        var id = Guid.NewGuid().ToString("N");
        _catalog.NoteFile(hash, _files.Length(hash));
        _catalog.AddSnapshot(id, _gameId, hash, _catalog.DeviceId,
            snapshots.Any(s => s.Id == local) ? local : null, DateTimeOffset.UtcNow);
        WriteTip(id);
        return true;
    }

    public bool Prepare()
    {
        Capture();
        if (_catalog.Conflicts(_gameId, includeMatchingGames: true).Count > 0)
            throw new IOException("In-game saves changed on more than one device. Choose which save to keep in RetroHub.");
        string? tip = _catalog.SingleTip(_gameId, includeMatchingGames: true);
        if (tip is null || (File.Exists(TipFile) && File.ReadAllText(TipFile) == tip)) return false;
        var snapshot = _catalog.UnifiedSnapshots(_gameId).Single(s => s.Id == tip);
        var content = ReadSnapshot(snapshot.ContentHash);
        ReplaceSaveAreas(content);
        WriteTip(tip);
        return true;
    }

    Dictionary<string, byte[]> ReadLocal()
    {
        var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, MaxRecursionDepth = 32 };
        long total = 0;
        foreach (string area in Areas)
        {
            string directory = Path.Combine(_folder, area);
            CheckForLinks(directory);
            if (!Directory.Exists(directory)) continue;
            foreach (string file in Directory.EnumerateFiles(directory, "*", options))
            {
                string relative = Path.GetRelativePath(_folder, file).Replace('\\', '/');
                CheckName(relative);
                using var source = File.OpenRead(file);
                var bytes = ReadBounded(source, source.Length, result.Count, ref total);
                bytes = ConvertHeader(relative, bytes, export: true);
                if (!result.TryAdd(relative, bytes)) throw new InvalidDataException("Duplicate Xbox 360 save filename.");
            }
        }
        return result;
    }

    bool SnapshotMatches(string hash, Dictionary<string, byte[]> current)
    {
        try
        {
            var previous = ReadSnapshot(hash, normalizeForCapture: true);
            return previous.Count == current.Count
                && current.All(file => previous.TryGetValue(file.Key, out var bytes) && file.Value.AsSpan().SequenceEqual(bytes));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException) { return false; }
    }

    Dictionary<string, byte[]> ReadSnapshot(string hash, bool normalizeForCapture = false)
    {
        using var input = _files.Open(hash);
        using var zip = new ZipArchive(input, ZipArchiveMode.Read, false, Encoding.UTF8);
        var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            if (!entry.FullName.StartsWith(_prefix, StringComparison.Ordinal))
                throw new InvalidDataException("This Xbox 360 save belongs to a different game or format.");
            string name = entry.FullName[_prefix.Length..];
            CheckName(name);
            using var source = entry.Open();
            var bytes = ReadBounded(source, entry.Length, result.Count, ref total);
            bytes = ConvertHeader(name, bytes, export: normalizeForCapture);
            if (!result.TryAdd(name, bytes)) throw new InvalidDataException("Duplicate Xbox 360 save filename.");
        }
        if (result.Count == 0) throw new InvalidDataException("The Xbox 360 save archive is empty.");
        return result;
    }

    byte[] ConvertHeader(string name, byte[] bytes, bool export)
    {
        if (!name.StartsWith(HeaderArea + "/", StringComparison.Ordinal)) return bytes;
        // Xenia writes a CON metadata header for an extracted save directory.
        // Both cores read the legacy XCONTENT_DATA_AGGREGATE representation.
        if (bytes.Length >= 0x511 && bytes.AsSpan(0, 4).SequenceEqual("CON "u8)
            && BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(0x344)) == 1
            && BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(0x360)) == _title)
        {
            var aggregate = new byte[0x148];
            bytes.AsSpan(0x344, 4).CopyTo(aggregate.AsSpan(4));
            bytes.AsSpan(0x411, 0x100).CopyTo(aggregate.AsSpan(8));
            bytes.AsSpan(0x371, 8).CopyTo(aggregate.AsSpan(0x138));
            bytes.AsSpan(0x360, 4).CopyTo(aggregate.AsSpan(0x140));
            var fileNameOffset = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(0x340));
            if (fileNameOffset >= 0x511 && fileNameOffset <= bytes.Length - 42 && bytes[(int)fileNameOffset] != 0)
                bytes.AsSpan((int)fileNameOffset, 42).CopyTo(aggregate.AsSpan(0x108));
            else
            {
                var fileName = Encoding.UTF8.GetBytes(Path.GetFileNameWithoutExtension(name));
                fileName.AsSpan(0, Math.Min(fileName.Length, 42)).CopyTo(aggregate.AsSpan(0x108));
            }
            bytes = aggregate;
        }
        if (bytes.Length != 0x148 || BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(4)) != 1
            || BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(0x140)) != _title) return bytes;
        // Alignment places the 64-bit owner at 0x138. Strip padding so builds
        // that leave padding uninitialized yield the same archive.
        var owner = bytes.AsSpan(0x138, 8);
        BinaryPrimitives.WriteUInt64BigEndian(owner, export ? ulong.MaxValue : _profile);
        BinaryPrimitives.WriteUInt32BigEndian(bytes, 1);
        bytes.AsSpan(0x132, 6).Clear();
        bytes.AsSpan(0x144, 4).Clear();
        return bytes;
    }

    void ReplaceSaveAreas(Dictionary<string, byte[]> content)
    {
        var transaction = Path.Combine(_identityFolder, "import-" + Guid.NewGuid().ToString("N"));
        var stage = Path.Combine(transaction, "incoming");
        var backup = Path.Combine(transaction, "backup");
        var moved = new List<string>();
        var installed = new List<string>();
        foreach (string area in Areas)
        {
            CheckForLinks(Path.Combine(_folder, area));
            Directory.CreateDirectory(Path.Combine(stage, area));
        }
        foreach (var (name, bytes) in content)
        {
            string path = Path.Combine(stage, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, bytes);
        }
        try
        {
            foreach (string area in Areas)
            {
                string target = Path.Combine(_folder, area);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (Directory.Exists(target))
                {
                    string old = Path.Combine(backup, area);
                    Directory.CreateDirectory(Path.GetDirectoryName(old)!);
                    Directory.Move(target, old);
                    moved.Add(area);
                }
                Directory.Move(Path.Combine(stage, area), target);
                installed.Add(area);
            }
        }
        catch
        {
            foreach (string area in installed) Directory.Move(Path.Combine(_folder, area), Path.Combine(stage, area));
            foreach (string area in moved) Directory.Move(Path.Combine(backup, area), Path.Combine(_folder, area));
            throw;
        }
        // Previous game files remain in the transaction's backup folder.
    }

    void WriteTip(string id)
    {
        Directory.CreateDirectory(_identityFolder);
        File.WriteAllText(TipFile + ".tmp", id);
        File.Move(TipFile + ".tmp", TipFile, overwrite: true);
    }

    static byte[] ReadBounded(Stream input, long length, int count, ref long total)
    {
        if (length < 0 || length > Limit - total || count >= 8192)
            throw new InvalidDataException("Xbox 360 in-game saves exceed transfer limits.");
        var bytes = new byte[(int)length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) throw new InvalidDataException("An Xbox 360 save changed while it was being read.");
        total += length;
        return bytes;
    }

    static void CheckName(string name)
    {
        if (!(name.StartsWith(SavedGame + "/", StringComparison.Ordinal) || name.StartsWith(HeaderArea + "/", StringComparison.Ordinal))
            || name.Length > 4096 || name.Split('/').Any(part => part is "" or "." or ".."
                || part.EndsWith('.') || part.EndsWith(' ') || part.Any(c => c < ' ' || "\\:*?\"<>|".Contains(c))))
            throw new InvalidDataException("Invalid Xbox 360 save filename.");
    }

    void CheckForLinks(string path)
    {
        for (var parent = new DirectoryInfo(path); parent is not null; parent = parent.Parent)
        {
            if (parent.LinkTarget is not null)
                throw new IOException("Linked Xbox 360 save directories cannot be synced.");
            if (Path.GetFullPath(_contentRoot) == parent.FullName) break;
        }
    }
}
