using System.Buffers.Binary;

namespace RetroHub.Sync;

// Offline access only. Writers operate on a private copy, never the running HDD.
internal sealed class XboxDisk : IDisposable
{
    readonly FileStream file;
    readonly bool qcow;
    readonly int cluster;
    readonly long l1, refs, size;
    readonly int l1Count, refClusters;
    const ulong Mask = 0x00fffffffffffe00;
    public XboxDisk(string path, bool writable)
    {
        file = new(path, FileMode.Open, writable ? FileAccess.ReadWrite : FileAccess.Read, FileShare.None);
        try
        {
            var h = ReadHost(0, 104);
            qcow = BinaryPrimitives.ReadUInt32BigEndian(h) == 0x514649fb;
            if (!qcow) { size = file.Length; return; }
            uint version = BE32(h, 4), bits = BE32(h, 20);
            if (version is not (2 or 3) || bits is < 12 or > 21 || BE64(h, 8) != 0 || BE32(h, 32) != 0 || BE32(h, 60) != 0)
                throw new InvalidDataException("Xbox disk must be a standalone, unencrypted QCOW2 without snapshots.");
            if (version == 3 && (BE64(h, 72) != 0 || BE32(h, 96) != 4))
                throw new InvalidDataException("Unsupported or unclean Xbox QCOW2 disk.");
            cluster = 1 << (int)bits; size = checked((long)BE64(h, 24));
            l1Count = checked((int)BE32(h, 36)); l1 = checked((long)BE64(h, 40));
            refs = checked((long)BE64(h, 48)); refClusters = checked((int)BE32(h, 56));
            if (size <= 0 || l1Count <= 0 || l1Count > 4_000_000 || refClusters <= 0 || refClusters > 1024)
                throw new InvalidDataException("Invalid Xbox disk geometry.");
        }
        catch { file.Dispose(); throw; }
    }
    static uint BE32(byte[] b, int i) => BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(i));
    static ulong BE64(byte[] b, int i) => BinaryPrimitives.ReadUInt64BigEndian(b.AsSpan(i));
    byte[] ReadHost(long pos, int count)
    {
        if (pos < 0 || pos > file.Length - count) throw new InvalidDataException("Truncated Xbox disk.");
        byte[] b = new byte[count]; file.Position = pos; file.ReadExactly(b); return b;
    }
    void WriteHost(long pos, ReadOnlySpan<byte> bytes) { file.Position = pos; file.Write(bytes); }
    ulong Entry(long pos) => BE64(ReadHost(pos, 8), 0);
    void PutEntry(long pos, ulong value) { Span<byte> b = stackalloc byte[8]; BinaryPrimitives.WriteUInt64BigEndian(b, value); WriteHost(pos, b); }
    long Allocate()
    {
        long pos = checked((file.Length + cluster - 1) / cluster * cluster);
        long index = pos / cluster, ri = index / (cluster / 2);
        if (ri >= (long)refClusters * cluster / 8) throw new InvalidDataException("QCOW2 refcount table is full.");
        long tableSlot = refs + ri * 8;
        long block = checked((long)(Entry(tableSlot) & Mask));
        file.SetLength(pos + cluster);
        if (block == 0)
        {
            // The new refcount block describes itself and the following data cluster.
            block = pos; PutEntry(tableSlot, (ulong)block);
            Span<byte> one = stackalloc byte[2]; BinaryPrimitives.WriteUInt16BigEndian(one, 1);
            WriteHost(block + (index % (cluster / 2)) * 2, one);
            pos += cluster; index++;
            if (index / (cluster / 2) != ri) throw new InvalidDataException("QCOW2 refcount boundary requires conversion.");
            file.SetLength(pos + cluster);
        }
        Span<byte> count = stackalloc byte[2]; BinaryPrimitives.WriteUInt16BigEndian(count, 1);
        WriteHost(block + (index % (cluster / 2)) * 2, count);
        return pos;
    }
    long Map(long offset, bool write)
    {
        if (!qcow) return offset;
        long guest = offset / cluster, first = guest / (cluster / 8), second = guest % (cluster / 8);
        if (first >= l1Count) throw new InvalidDataException("QCOW2 L1 outside disk.");
        long slot = l1 + first * 8; ulong entry = Entry(slot);
        if ((entry & Mask) == 0)
        {
            if (!write) return -1;
            entry = (ulong)Allocate() | (1UL << 63); PutEntry(slot, entry);
        }
        else if (write && (entry & (1UL << 63)) == 0)
            throw new InvalidDataException("Shared QCOW2 tables require flattening before save sync.");
        slot = checked((long)(entry & Mask)) + second * 8; entry = Entry(slot);
        if ((entry & (1UL << 62)) != 0) throw new InvalidDataException("Compressed QCOW2 clusters require flattening before save sync.");
        if ((entry & Mask) == 0 || (entry & 1) != 0)
        {
            if (!write) return -1;
            entry = (ulong)Allocate() | (1UL << 63); PutEntry(slot, entry);
        }
        else if (write && (entry & (1UL << 63)) == 0)
            throw new InvalidDataException("Shared QCOW2 data requires flattening before save sync.");
        return checked((long)(entry & Mask)) + offset % cluster;
    }
    public byte[] Read(long offset, int count)
    {
        if (offset < 0 || count < 0 || offset > size - count) throw new InvalidDataException("Xbox disk read out of bounds.");
        byte[] result = new byte[count];
        for (int i = 0; i < count;)
        {
            int n = qcow ? Math.Min(count - i, cluster - (int)((offset + i) % cluster)) : count - i;
            long host = Map(offset + i, false);
            if (host >= 0) ReadHost(host, n).CopyTo(result, i);
            i += n;
        }
        return result;
    }
    public void Write(long offset, ReadOnlySpan<byte> data)
    {
        if (offset < 0 || offset > size - data.Length) throw new InvalidDataException("Xbox disk write out of bounds.");
        for (int i = 0; i < data.Length;)
        {
            int n = qcow ? Math.Min(data.Length - i, cluster - (int)((offset + i) % cluster)) : data.Length - i;
            WriteHost(Map(offset + i, true), data.Slice(i, n)); i += n;
        }
    }
    public void Dispose() { if (file.CanWrite) file.Flush(true); file.Dispose(); }
}
