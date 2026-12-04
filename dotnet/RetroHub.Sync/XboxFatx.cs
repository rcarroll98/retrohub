using System.Buffers.Binary;
using System.Text;

namespace RetroHub.Sync;

internal sealed class XboxFatx
{
    const long Partition = 0xabe80000, PartitionSize = 0x1312d6000;
    readonly XboxDisk disk;
    readonly int clusterSize, width, count;
    readonly long fat, data;
    readonly uint root;
    readonly Dictionary<uint, uint> fatCache = [];
    internal sealed record Entry(string Name, bool Directory, uint Cluster, uint Size, long Offset);
    public XboxFatx(XboxDisk disk)
    {
        this.disk = disk;
        var h = disk.Read(Partition, 4096);
        if (!h.AsSpan(0, 4).SequenceEqual("FATX"u8)) throw new InvalidDataException("Xbox user partition is not FATX.");
        uint sectors = U32(h, 8); root = U32(h, 12);
        if (sectors == 0 || sectors > 128 || (sectors & (sectors - 1)) != 0) throw new InvalidDataException("Invalid FATX cluster size.");
        clusterSize = (int)sectors * 512;
        long max = PartitionSize / clusterSize + 1; width = max < 0xfff0 ? 2 : 4;
        fat = Partition + 4096; data = fat + ((max * width + 4095) / 4096 * 4096);
        count = (int)((Partition + PartitionSize - data) / clusterSize);
        Check(root);
    }
    static uint U32(byte[] b, int i) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(i));
    void Check(uint c) { if (c < 1 || c > count) throw new InvalidDataException("FATX cluster out of bounds."); }
    long Offset(uint c) { Check(c); return data + (c - 1L) * clusterSize; }
    uint Next(uint c)
    {
        Check(c);
        if (fatCache.TryGetValue(c, out var cached)) return cached;
        // Cache a page rather than seeking once per free cluster.
        uint first = c / (uint)(4096 / width) * (uint)(4096 / width);
        var page = disk.Read(fat + first * width, 4096);
        for (int i = 0; i < 4096 / width; i++)
            fatCache[first + (uint)i] = width == 2 ? BinaryPrimitives.ReadUInt16LittleEndian(page.AsSpan(i * width)) : U32(page, i * width);
        return fatCache[c];
    }
    void Set(uint c, uint value)
    {
        Check(c); byte[] b = new byte[width];
        if (width == 2) BinaryPrimitives.WriteUInt16LittleEndian(b, (ushort)value);
        else BinaryPrimitives.WriteUInt32LittleEndian(b, value);
        disk.Write(fat + c * width, b); fatCache[c] = value;
    }
    uint End => width == 2 ? 0xffffu : 0xffffffffu;
    List<uint> Chain(uint start)
    {
        List<uint> result = []; HashSet<uint> seen = [];
        for (uint c = start; c < (width == 2 ? 0xfff8u : 0xfffffff8u); c = Next(c))
        {
            Check(c); if (!seen.Add(c) || seen.Count > 131072) throw new InvalidDataException("Invalid FATX chain.");
            result.Add(c);
        }
        return result;
    }
    List<Entry> Entries(uint dir)
    {
        List<Entry> result = [];
        foreach (uint c in Chain(dir))
        {
            var b = disk.Read(Offset(c), clusterSize);
            for (int i = 0; i < b.Length; i += 64)
            {
                int n = b[i]; if (n is 0 or 255) return result;
                if (n == 229) continue;
                if (n > 42) throw new InvalidDataException("Invalid FATX filename.");
                var name = Encoding.Latin1.GetString(b, i + 2, n); ValidateName(name);
                result.Add(new(name, (b[i + 1] & 16) != 0, U32(b, i + 44), U32(b, i + 48), Offset(c) + i));
            }
        }
        return result;
    }
    Entry? Find(uint dir, string name) => Entries(dir).SingleOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    internal static void ValidateName(string name)
    {
        if (name.Length is 0 or > 42 || name is "." or ".." || name.Any(c => c < 32 || c > 255 || "\\/:*?\"<>|".Contains(c)) || name.EndsWith('.') || name.EndsWith(' '))
            throw new InvalidDataException("Unsafe Xbox save filename.");
    }
    public Dictionary<string, byte[]> Export(string title)
    {
        Dictionary<string, byte[]> result = new(StringComparer.OrdinalIgnoreCase); HashSet<uint> visited = [];
        long total = 0;
        void Walk(Entry entry, string path, int depth)
        {
            if (depth > 32 || result.Count > 8192) throw new InvalidDataException("Xbox save tree exceeds limits.");
            if (entry.Directory)
            {
                if (!visited.Add(entry.Cluster)) throw new InvalidDataException("Cyclic Xbox save tree.");
                foreach (var child in Entries(entry.Cluster)) Walk(child, path + "/" + child.Name, depth + 1);
            }
            else
            {
                total += entry.Size; if (total > 256L * 1024 * 1024) throw new InvalidDataException("Xbox save exceeds 256 MB.");
                var bytes = new byte[entry.Size]; int at = 0;
                if (entry.Size > 0) foreach (uint c in Chain(entry.Cluster))
                {
                    int n = Math.Min(clusterSize, bytes.Length - at); if (n <= 0) break;
                    disk.Read(Offset(c), n).CopyTo(bytes, at); at += n;
                }
                if (at != bytes.Length || !result.TryAdd(path, bytes)) throw new InvalidDataException("Invalid Xbox save data.");
            }
        }
        foreach (string area in new[] { "UDATA", "TDATA" })
        {
            var parent = Find(root, area);
            if (parent is null) continue;
            if (!parent.Directory) throw new InvalidDataException("Xbox save area is not a directory.");
            var game = Find(parent.Cluster, title);
            if (game is not null) Walk(game, area + "/" + title, 0);
        }
        return result;
    }
    uint Allocate(int n, bool directory = false)
    {
        List<uint> free = [];
        for (uint c = 1; c <= count && free.Count < n; c++) if (Next(c) == 0) free.Add(c);
        if (free.Count != n) throw new IOException("Xbox HDD has insufficient free space for this save.");
        for (int i = 0; i < n; i++)
        {
            Set(free[i], i + 1 == n ? End : free[i + 1]);
            byte[] blank = new byte[clusterSize]; if (directory) Array.Fill(blank, (byte)255);
            disk.Write(Offset(free[i]), blank);
        }
        return free[0];
    }
    long Slot(uint directory)
    {
        var chain = Chain(directory);
        foreach (uint c in chain)
        {
            var b = disk.Read(Offset(c), clusterSize);
            for (int i = 0; i < b.Length; i += 64) if (b[i] is 0 or 255 or 229) return Offset(c) + i;
        }
        uint more = Allocate(1, true); Set(chain[^1], more); return Offset(more);
    }
    Entry Add(uint parent, string name, bool directory, byte[]? content)
    {
        ValidateName(name);
        uint start = directory ? Allocate(1, true) : content!.Length == 0 ? 0 : Allocate((content.Length + clusterSize - 1) / clusterSize);
        if (!directory && content!.Length > 0)
        {
            int at = 0;
            foreach (uint c in Chain(start)) { int n = Math.Min(clusterSize, content.Length - at); disk.Write(Offset(c), content.AsSpan(at, n)); at += n; }
        }
        long slot = Slot(parent); byte[] b = new byte[64]; b[0] = (byte)name.Length; b[1] = directory ? (byte)16 : (byte)32;
        Encoding.Latin1.GetBytes(name).CopyTo(b, 2); BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(44), start);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(48), (uint)(content?.Length ?? 0));
        // FAT date: 2000-01-01. Valid on the original dashboard as well as emulators.
        for (int i = 54; i < 64; i += 4) BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(i), 0x2821);
        disk.Write(slot, b); return new(name, directory, start, (uint)(content?.Length ?? 0), slot);
    }
    void Delete(Entry entry, HashSet<uint> seen, int depth = 0)
    {
        if (depth > 32) throw new InvalidDataException("Xbox directory depth exceeded.");
        if (entry.Cluster > 0)
        {
            var chain = Chain(entry.Cluster);
            foreach (var c in chain) if (!seen.Add(c)) throw new InvalidDataException("Cross-linked FATX save.");
            if (entry.Directory) foreach (var child in Entries(entry.Cluster)) Delete(child, seen, depth + 1);
            foreach (uint c in chain) Set(c, 0);
        }
        disk.Write(entry.Offset, new byte[] {229});
    }
    public void Import(string title, IReadOnlyDictionary<string, byte[]> files)
    {
        HashSet<uint> owned = []; int nodes = 0;
        void Validate(uint first, bool directory, int depth)
        {
            if (depth > 64 || ++nodes > 100000) throw new InvalidDataException("Invalid Xbox volume tree.");
            if (first == 0 && !directory) return;
            foreach (uint c in Chain(first)) if (!owned.Add(c)) throw new InvalidDataException("Cross-linked Xbox volume; original disk retained.");
            if (directory) foreach (var child in Entries(first)) Validate(child.Cluster, child.Directory, depth + 1);
        }
        Validate(root, true, 0);
        // Free only this title's trees; all writes take place on a disposable disk copy.
        foreach (string area in new[] { "UDATA", "TDATA" })
        {
            var parent = Find(root, area) ?? Add(root, area, true, null);
            if (!parent.Directory) throw new InvalidDataException("Invalid Xbox save area.");
            var old = Find(parent.Cluster, title);
            if (old is not null) Delete(old, []);
            var selected = files.Where(f => f.Key.StartsWith(area + "/" + title + "/", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (selected.Length == 0) continue;
            var game = Add(parent.Cluster, title, true, null);
            foreach (var (path, bytes) in selected.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                string[] parts = path.Split('/'); var dir = game;
                for (int i = 2; i < parts.Length - 1; i++)
                {
                    dir = Find(dir.Cluster, parts[i]) ?? Add(dir.Cluster, parts[i], true, null);
                    if (!dir.Directory) throw new InvalidDataException("Conflicting Xbox save path.");
                }
                if (Find(dir.Cluster, parts[^1]) is not null) throw new InvalidDataException("Duplicate Xbox save path.");
                Add(dir.Cluster, parts[^1], false, bytes);
            }
        }
    }
}
