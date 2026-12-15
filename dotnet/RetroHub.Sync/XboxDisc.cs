using System.Buffers.Binary;
using System.Text;

namespace RetroHub.Sync;

public static class XboxDisc
{
    private const int SectorSize = 2048;
    private static readonly long[] Partitions = [0, 0xFB20, 0x20600, 0x2080000, 0xFD90000, 0x18300000];

    public static uint? ReadXbox360TitleId(string path)
    {
        try
        {
            if (Directory.Exists(path)) path = Path.Combine(path, "default.xex");
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return ReadXbox360TitleId(stream);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }

    public static uint? ReadXbox360TitleId(Stream stream)
    {
        if (!stream.CanSeek) return null;
        long original = stream.Position;
        try
        {
            Span<byte> header = stackalloc byte[24];
            if (!ReadAt(stream, 0, header)) return null;
            var magic = header[..4];
            if (magic.SequenceEqual("CON "u8) || magic.SequenceEqual("PIRS"u8) || magic.SequenceEqual("LIVE"u8))
            {
                // XContent metadata stores the title ID at 0x360, including Games on Demand.
                if (!ReadAt(stream, 0x360, header[..4])) return null;
                uint packageTitle = BinaryPrimitives.ReadUInt32BigEndian(header);
                return packageTitle == 0 ? null : packageTitle;
            }

            if (FindExecutable(stream) is not { System: "xbox360" } exe ||
                exe.Length < header.Length || !ReadAt(stream, exe.Offset, header)) return null;
            uint headerBytes = BinaryPrimitives.ReadUInt32BigEndian(header[8..]);
            uint count = BinaryPrimitives.ReadUInt32BigEndian(header[20..]);
            if (headerBytes > exe.Length || count > 4096 || headerBytes < 24L + 8L * count) return null;
            var entries = new byte[8 * (int)count];
            if (!ReadAt(stream, exe.Offset + header.Length, entries)) return null;
            for (int pos = 0; pos < entries.Length; pos += 8)
            {
                // XEX_HEADER_EXECUTION_INFO is a six-word structure with the title ID in word four.
                if (BinaryPrimitives.ReadUInt32BigEndian(entries.AsSpan(pos)) != 0x00040006) continue;
                uint info = BinaryPrimitives.ReadUInt32BigEndian(entries.AsSpan(pos + 4));
                if (info < 24L + entries.Length || (long)info + 24 > headerBytes ||
                    !ReadAt(stream, exe.Offset + info + 12, header[..4])) return null;
                uint title = BinaryPrimitives.ReadUInt32BigEndian(header);
                return title == 0 ? null : title;
            }
            return null;
        }
        finally { stream.Position = original; }
    }

    private static bool ReadAt(Stream stream, long offset, Span<byte> bytes)
    {
        if (offset < 0 || offset > stream.Length - bytes.Length) return false;
        stream.Position = offset;
        return stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false) == bytes.Length;
    }

    private static (string System, long Offset, long Length)? FindExecutable(Stream stream)
    {
        if (!stream.CanSeek) return null;
        long length = stream.Length;

        Span<byte> magic = stackalloc byte[4];
        if (ReadAt(stream, 0, magic))
        {
            if (magic.SequenceEqual("XBEH"u8)) return ("xbox", 0, length);
            if (magic.SequenceEqual("XEX2"u8) || magic.SequenceEqual("XEX1"u8)) return ("xbox360", 0, length);
        }
        Span<byte> descriptor = stackalloc byte[28];
        foreach (long partition in Partitions)
        {
            if (!ReadAt(stream, partition + 32 * SectorSize, descriptor) ||
                !descriptor[..20].SequenceEqual("MICROSOFT*XBOX*MEDIA"u8)) continue;
            long root = partition + (long)BinaryPrimitives.ReadUInt32LittleEndian(descriptor[20..]) * SectorSize;
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(descriptor[24..]);
            if (size is < 14 or > 32 * 1024 * 1024 || root > length - size) continue;
            var directory = new byte[(int)size];
            if (!ReadAt(stream, root, directory)) continue;

            var pending = new Stack<int>();
            var seen = new HashSet<int>();
            pending.Push(0);
            while (pending.TryPop(out int offset))
            {
                if (offset > directory.Length - 14 || !seen.Add(offset)) continue;
                var entry = directory.AsSpan(offset);
                int nameLength = entry[13];
                if (nameLength == 11 && entry.Length >= 14 + nameLength && (entry[12] & 0x10) == 0)
                {
                    string name = Encoding.ASCII.GetString(entry.Slice(14, nameLength));
                    bool xbe = name.Equals("default.xbe", StringComparison.OrdinalIgnoreCase);
                    if (xbe || name.Equals("default.xex", StringComparison.OrdinalIgnoreCase))
                    {
                        long executable = partition + (long)BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]) * SectorSize;
                        if (ReadAt(stream, executable, magic))
                        {
                            long fileLength = Math.Min(length - executable, BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]));
                            if (xbe && magic.SequenceEqual("XBEH"u8)) return ("xbox", executable, fileLength);
                            if (!xbe && (magic.SequenceEqual("XEX2"u8) || magic.SequenceEqual("XEX1"u8))) return ("xbox360", executable, fileLength);
                        }
                    }
                }
                for (int i = 0; i < 4; i += 2)
                {
                    int child = BinaryPrimitives.ReadUInt16LittleEndian(entry[i..]);
                    if (child is not (0 or 65535)) pending.Push(child * 4);
                }
            }
        }
        return null;
    }
}
