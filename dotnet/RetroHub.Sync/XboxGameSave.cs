using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace RetroHub.Sync;

// Portable normal saves, not emulator memory states. Versioned ZIPs contain only
// one XBE title's files; EEPROM, HDD keys, BIOS, caches and other titles stay local.
public static class XboxGameSave
{
    const string Marker = "retrohub-xbox-save-v1/";
    const long Limit = 256L * 1024 * 1024;
    public static string TitleId(string game)
        => BinaryPrimitives.ReadUInt32LittleEndian(Certificate(game, 12).AsSpan(8)).ToString("x8");
    internal static byte[] Certificate(string game, int count)
    {
        using var file = File.OpenRead(game);
        byte[] Read(long offset, int count) { file.Position = offset; var b = new byte[count]; file.ReadExactly(b); return b; }
        uint U32(byte[] b, int i) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(i));
        long xbe = 0;
        if (!Read(0, 4).AsSpan().SequenceEqual("XBEH"u8))
        {
            bool found = false;
            foreach (long partition in new long[] {0, 0x18300000, 0xfd90000, 0x2080000})
            {
                if (partition + 32 * 2048 + 2048 > file.Length) continue;
                var vd = Read(partition + 32 * 2048, 2048);
                if (!vd.AsSpan(0, 20).SequenceEqual("MICROSOFT*XBOX*MEDIA"u8)) continue;
                uint length = U32(vd, 24); if (length is < 14 or > 16 * 1024 * 1024) throw new InvalidDataException("Invalid Xbox root directory.");
                var dir = Read(partition + U32(vd, 20) * 2048L, (int)length);
                HashSet<int> seen = []; Stack<int> pending = new(); pending.Push(0);
                while (pending.TryPop(out int i))
                {
                    if (!seen.Add(i) || seen.Count > 65536 || i < 0 || i + 14 > dir.Length) throw new InvalidDataException("Invalid XDVDFS directory.");
                    if (dir[i + 13] <= 42 && i + 14 + dir[i + 13] <= dir.Length && Encoding.ASCII.GetString(dir, i + 14, dir[i + 13]).Equals("default.xbe", StringComparison.OrdinalIgnoreCase))
                    { xbe = partition + U32(dir, i + 4) * 2048L; found = true; break; }
                    for (int child = 0; child < 4; child += 2)
                    {
                        int node = BinaryPrimitives.ReadUInt16LittleEndian(dir.AsSpan(i + child));
                        if (node is not (0 or 65535)) pending.Push(node * 4);
                    }
                }
                if (found) break;
            }
            if (!found) throw new InvalidDataException("Cannot identify this Xbox game's normal save folder.");
        }
        var h = Read(xbe, 0x11c);
        if (!h.AsSpan(0, 4).SequenceEqual("XBEH"u8)) throw new InvalidDataException("Invalid Xbox executable.");
        long certificate = (long)U32(h, 0x118) - U32(h, 0x104);
        if (certificate < 0x11c || certificate > 16 * 1024 * 1024) throw new InvalidDataException("Invalid XBE certificate.");
        return Read(xbe + certificate, count);
    }
    static string LocalMarker(string directory) => Path.Combine(directory, ".xbox-save-tip");
    public static string? Capture(string gamePath, string directory, bool android, FileStore files, Catalog catalog, string gameId, string author)
    {
        string title = TitleId(gamePath);
        Dictionary<string, byte[]> content;
        if (android) content = ReadFolder(directory, title);
        else
        {
            using var disk = new XboxDisk(DiskPath(directory, null), false);
            content = new XboxFatx(disk).Export(title);
        }
        if (!android) XboxSaveSigning.Convert(content, title, gamePath, directory, toPc: false);
        if (content.Count == 0 && !File.Exists(LocalMarker(directory))) return null;
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true, Encoding.UTF8))
        {
            if (content.Count == 0)
            {
                var empty = zip.CreateEntry(Marker + "UDATA/" + title + "/");
                empty.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
            }
            foreach (var (path, bytes) in content.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                var entry = zip.CreateEntry(Marker + path, CompressionLevel.Fastest);
                entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using var output = entry.Open(); output.Write(bytes);
            }
        }
        memory.Position = 0; string hash = files.Import(memory);
        if (File.Exists(LocalMarker(directory)))
        {
            string loaded = File.ReadAllText(LocalMarker(directory));
            if (catalog.Snapshots(gameId).Any(s => s.Id == loaded && s.ContentHash == hash)) return hash;
        }
        var tip = catalog.SingleTip(gameId);
        if (tip is not null && catalog.Snapshots(gameId).Any(s => s.Id == tip && s.ContentHash == hash))
        { File.WriteAllText(LocalMarker(directory), tip); return hash; }
        catalog.NoteFile(hash, files.Length(hash));
        // Parent the snapshot on what THIS device loaded, preserving offline conflicts.
        string? parent = File.Exists(LocalMarker(directory)) ? File.ReadAllText(LocalMarker(directory)) : tip;
        string id = Guid.NewGuid().ToString("N");
        catalog.AddSnapshot(id, gameId, hash, author, parent, DateTimeOffset.UtcNow);
        File.WriteAllText(LocalMarker(directory), id); return hash;
    }
    public static bool RestoreLatest(string gamePath, string directory, string? bios, bool android, FileStore files, Catalog catalog, string gameId)
    {
        if (catalog.Conflicts(gameId).Count > 0) throw new IOException("Xbox saves conflict. Resolve the save conflict before playing.");
        string? tip = catalog.SingleTip(gameId);
        if (tip is null) return false;
        bool alreadyLoaded = File.Exists(LocalMarker(directory)) && File.ReadAllText(LocalMarker(directory)) == tip;
        if (alreadyLoaded && (android || TitleId(gamePath) != "5345000a" || File.Exists(Path.Combine(directory, ".xbox-jsrf-signing-v1")))) return false;
        var snapshot = catalog.Snapshots(gameId).Single(s => s.Id == tip);
        if (!files.Contains(snapshot.ContentHash)) throw new IOException("The Xbox save has not downloaded yet. Sync before playing.");
        string title = TitleId(gamePath);
        using var input = files.Open(snapshot.ContentHash);
        using var zip = new ZipArchive(input, ZipArchiveMode.Read, false, Encoding.UTF8);
        // Older generic archives contain xemu settings rather than portable saves.
        if (!zip.Entries.Any(e => e.FullName.StartsWith(Marker, StringComparison.Ordinal))) return false;
        Dictionary<string, byte[]> content = new(StringComparer.OrdinalIgnoreCase); long total = 0;
        foreach (var entry in zip.Entries)
        {
            if (!entry.FullName.StartsWith(Marker, StringComparison.Ordinal)) throw new InvalidDataException("Mixed Xbox save archive.");
            string path = entry.FullName[Marker.Length..]; string[] parts = path.Split('/');
            if (path == "UDATA/" + title + "/" && entry.Length == 0) continue;
            if (parts.Length is < 3 or > 35 || parts[0] is not ("UDATA" or "TDATA") || parts[1] != title) throw new InvalidDataException("Xbox save belongs to a different game.");
            foreach (string part in parts) XboxFatx.ValidateName(part);
            total += entry.Length;
            if (entry.Length < 0 || total > Limit || content.Count >= 8192) throw new InvalidDataException("Xbox save exceeds transfer limits.");
            using var source = entry.Open(); var bytes = new byte[entry.Length]; source.ReadExactly(bytes);
            if (source.ReadByte() != -1 || !content.TryAdd(path, bytes)) throw new InvalidDataException("Invalid Xbox save archive.");
        }
        if (android) WriteFolder(directory, title, content);
        else
        {
            XboxSaveSigning.Convert(content, title, gamePath, directory, toPc: true);
            ImportDisk(DiskPath(directory, bios), title, content);
            if (title == "5345000a") File.WriteAllText(Path.Combine(directory, ".xbox-jsrf-signing-v1"), tip);
        }
        Directory.CreateDirectory(directory); File.WriteAllText(LocalMarker(directory), tip); return true;
    }
    static Dictionary<string, byte[]> ReadFolder(string directory, string title)
    {
        Dictionary<string, byte[]> files = new(StringComparer.OrdinalIgnoreCase); long total = 0;
        string? Child(string parent, string name)
        {
            if (!Directory.Exists(parent)) return null;
            var match = Directory.EnumerateDirectories(parent).SingleOrDefault(p => Path.GetFileName(p).Equals(name, StringComparison.OrdinalIgnoreCase));
            if (match is not null && (File.GetAttributes(match) & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked Xbox save folders cannot be synced.");
            return match;
        }
        IEnumerable<string> Walk(string root, int depth = 0)
        {
            if (depth > 32) throw new IOException("Xbox save nesting limit exceeded.");
            foreach (var entry in Directory.EnumerateFileSystemEntries(root))
            {
                var attrs = File.GetAttributes(entry);
                if ((attrs & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked Xbox saves cannot be synced.");
                if ((attrs & FileAttributes.Directory) != 0) { foreach (var file in Walk(entry, depth + 1)) yield return file; }
                else yield return entry;
            }
        }
        foreach (string area in new[] { "UDATA", "TDATA" })
        {
            string? partition = Child(directory, "Partition1");
            string? areaPath = partition is null ? null : Child(partition, area);
            string? root = areaPath is null ? null : Child(areaPath, title);
            if (root is null) continue;
            foreach (string path in Walk(root))
            {
                string relative = Path.GetRelativePath(root, path).Replace('\\', '/');
                foreach (string part in relative.Split('/')) XboxFatx.ValidateName(part);
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked Xbox save files cannot be synced.");
                var size = new FileInfo(path).Length;
                if (size > Limit - total || files.Count >= 8192) throw new IOException("Xbox saves exceed transfer limits.");
                var data = File.ReadAllBytes(path); total += data.Length;
                if (total > Limit) throw new IOException("Xbox saves exceed transfer limits.");
                files.Add(area + "/" + title + "/" + relative, data);
            }
        }
        return files;
    }
    static void WriteFolder(string directory, string title, Dictionary<string, byte[]> files)
    {
        // Each title tree has a recoverable backup; other games and machine identity stay local.
        foreach (string area in new[] { "UDATA", "TDATA" })
        {
            string target = Path.Combine(directory, "Partition1", area, title);
            string stage = target + ".incoming-" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(stage);
            foreach (var (path, bytes) in files.Where(p => p.Key.StartsWith(area + "/", StringComparison.Ordinal)))
            {
                string dest = Path.Combine(stage, path[(area.Length + 10)..].Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!); File.WriteAllBytes(dest, bytes);
            }
            string backup = target + ".backup-" + Guid.NewGuid().ToString("N");
            if (Directory.Exists(target)) Directory.Move(target, backup);
            try { Directory.Move(stage, target); }
            catch { if (Directory.Exists(backup)) Directory.Move(backup, target); throw; }
        }
    }
    internal static void ImportDisk(string path, string title, IReadOnlyDictionary<string, byte[]> content)
    {
        // FileShare.None verifies xemu is stopped and prevents a parallel open.
        string copy = path + ".incoming-" + Guid.NewGuid().ToString("N");
        try
        {
            using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Delete);
            using (var dest = new FileStream(copy, FileMode.CreateNew, FileAccess.Write, FileShare.None)) source.CopyTo(dest);
            using (var disk = new XboxDisk(copy, true))
            {
                var volume = new XboxFatx(disk); volume.Import(title, content);
                var check = volume.Export(title);
                if (check.Count != content.Count || content.Any(p => !check.TryGetValue(p.Key, out var b) || !b.AsSpan().SequenceEqual(p.Value)))
                    throw new IOException("Xbox save verification failed; original disk was retained.");
            }
            File.Replace(copy, path, path + ".save-backup-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss") + "-" + Guid.NewGuid().ToString("N"));
        }
        finally { if (File.Exists(copy)) File.Delete(copy); }
    }
    static string DiskPath(string directory, string? bios)
    {
        string config = Path.Combine(directory, "xemu.toml");
        if (File.Exists(config)) foreach (string line in File.ReadLines(config))
        {
            string text = line.Trim();
            if (!text.StartsWith("hdd_path", StringComparison.Ordinal)) continue;
            int equals = text.IndexOf('='); string value = text[(equals + 1)..].Trim().Trim('"').Replace("\\\\", "\\");
            if (File.Exists(value)) return value;
        }
        if (!string.IsNullOrEmpty(bios) && Directory.Exists(bios))
        {
            var parent = Directory.GetParent(bios)?.FullName;
            var roots = new[] { bios, parent }.Where(p => p is not null).Distinct().ToArray();
            var candidates = roots.SelectMany(p => Directory.EnumerateFiles(p!, "*", SearchOption.TopDirectoryOnly)
                .Concat(Directory.EnumerateDirectories(p!).SelectMany(d => Directory.EnumerateFiles(d, "*", SearchOption.TopDirectoryOnly))))
                .Where(p => Path.GetExtension(p).Equals(".qcow2", StringComparison.OrdinalIgnoreCase) || Path.GetExtension(p).Equals(".qcow", StringComparison.OrdinalIgnoreCase)).Distinct().ToArray();
            if (candidates.Length == 1) return candidates[0];
        }
        throw new IOException("Cannot identify xemu's HDD for normal save sync. Start xemu once with its BIOS/HDD folder selected.");
    }
}
