using System.Buffers.Binary;
using System.Text;

namespace RetroHub.Sync.Tests;

public sealed class XboxDiscTitleIdTests
{
    // A compact XDVDFS image with the launch executable in the second root entry.
    private static byte[] Disc(bool xbox360)
    {
        const int sector = 2048;
        var data = new byte[35 * sector];
        var volume = data.AsSpan(32 * sector);
        "MICROSOFT*XBOX*MEDIA"u8.CopyTo(volume);
        BinaryPrimitives.WriteUInt32LittleEndian(volume[20..], 33);
        BinaryPrimitives.WriteUInt32LittleEndian(volume[24..], sector);
        var directory = data.AsSpan(33 * sector);
        BinaryPrimitives.WriteUInt16LittleEndian(directory[2..], 8);
        directory[13] = 5;
        "audio"u8.CopyTo(directory[14..]);
        var entry = directory[32..];
        BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], 34);
        BinaryPrimitives.WriteUInt32LittleEndian(entry[8..], sector);
        entry[13] = 11;
        Encoding.ASCII.GetBytes(xbox360 ? "DEFAULT.XEX" : "default.xbe", entry[14..]);
        var exe = data.AsSpan(34 * sector);
        (xbox360 ? "XEX2"u8 : "XBEH"u8).CopyTo(exe);
        if (!xbox360)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(exe[0x104..], 0x10000);
            BinaryPrimitives.WriteUInt32LittleEndian(exe[0x118..], 0x10200);
            BinaryPrimitives.WriteUInt32LittleEndian(exe[0x208..], 0x12345678);
        }
        return data;
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(true, 0xFB20)]
    [InlineData(true, 0x20600)]
    [InlineData(false, 0)]
    public void Reads_the_same_360_title_from_a_disc_or_loose_executable(bool disc, int partitionOffset)
    {
        var image = Disc(true);
        var xex = image.AsSpan(34 * 2048);
        BinaryPrimitives.WriteUInt32BigEndian(xex[8..], 80);
        BinaryPrimitives.WriteUInt32BigEndian(xex[20..], 2);
        BinaryPrimitives.WriteUInt32BigEndian(xex[32..], 0x00040006);
        BinaryPrimitives.WriteUInt32BigEndian(xex[36..], 48);
        BinaryPrimitives.WriteUInt32BigEndian(xex[60..], 0x555307d4);
        byte[] contents = disc ? image : xex.ToArray();
        if (partitionOffset != 0)
        {
            var padded = new byte[partitionOffset + contents.Length];
            contents.CopyTo(padded, partitionOffset);
            contents = padded;
        }
        using var stream = new MemoryStream(contents);
        stream.Position = 11;
        Assert.Equal(0x555307d4u, XboxDisc.ReadXbox360TitleId(stream));
        Assert.Equal(11, stream.Position);
    }

    [Theory]
    [InlineData("CON ")]
    [InlineData("LIVE")]
    [InlineData("PIRS")]
    public void Reads_the_title_from_a_content_package(string magic)
    {
        var bytes = new byte[0x400];
        Encoding.ASCII.GetBytes(magic).CopyTo(bytes, 0);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x360), 0x4d5307d5);
        using var stream = new MemoryStream(bytes);
        Assert.Equal(0x4d5307d5u, XboxDisc.ReadXbox360TitleId(stream));
    }

    [Fact]
    public void Invalid_header_offsets_cannot_select_another_games_profile()
    {
        var image = Disc(true);
        var xex = image.AsSpan(34 * 2048);
        BinaryPrimitives.WriteUInt32BigEndian(xex[8..], 48);
        BinaryPrimitives.WriteUInt32BigEndian(xex[20..], 1);
        BinaryPrimitives.WriteUInt32BigEndian(xex[24..], 0x00040006);
        BinaryPrimitives.WriteUInt32BigEndian(xex[28..], 512);
        BinaryPrimitives.WriteUInt32BigEndian(xex[524..], 0x555307d4);
        using var stream = new MemoryStream(image);
        Assert.Null(XboxDisc.ReadXbox360TitleId(stream));
    }

}
