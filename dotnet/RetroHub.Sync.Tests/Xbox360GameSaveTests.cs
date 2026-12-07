using System.Buffers.Binary;

namespace RetroHub.Sync.Tests;

public sealed class Xbox360GameSaveTests
{
    const string Title = "464F0800";
    const string PhoneProfile = "E030000000000001";
    const string HandheldProfile = "E030000000000002";

    [Fact]
    public async Task Paired_devices_restore_the_latest_in_game_save_and_keep_profiles_local()
    {
        await using var phone = TestNode.Create();
        await using var handheld = TestNode.Create();
        await TestNode.Pair(phone, handheld);
        byte[] disc = [1, 2, 3];
        string rom = phone.Node.Files.Import(disc);
        string game = phone.Node.Catalog.AddLocalGame("Fixture", "xbox360", rom, disc.Length);
        var source = new Xbox360GameSave(phone.Root, Title, PhoneProfile, phone.Node.Files, phone.Node.Catalog, game);
        handheld.Node.Files.Import(disc);
        string matchingGame = handheld.Node.Catalog.AddLocalGame("Fixture (PC)", "xbox360", rom, disc.Length);
        var destination = new Xbox360GameSave(handheld.Root, Title, HandheldProfile, handheld.Node.Files, handheld.Node.Catalog, matchingGame,
            contentRoot: Path.Combine(handheld.Root, "content"));
        string sourceSave = SavePath(phone.Root, PhoneProfile);
        string destinationSave = SavePath(handheld.Root, HandheldProfile);
        Write(sourceSave, [11]);
        string localProfile = Path.Combine(phone.Root, "content", PhoneProfile, "FFFE07D1", "Account");
        Write(localProfile, [90]);
        var header = new byte[0x148];
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt64BigEndian(header.AsSpan(0x138), Convert.ToUInt64(PhoneProfile, 16));
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(0x140), Convert.ToUInt32(Title, 16));
        Write(HeaderPath(phone.Root, PhoneProfile), header);

        Assert.True(source.Capture());
        await handheld.Node.SyncWithAsync(phone.Node.Catalog.DeviceId);
        Assert.True(destination.Prepare());
        Assert.Equal(new byte[] { 11 }, File.ReadAllBytes(destinationSave));
        Assert.Equal(Convert.ToUInt64(HandheldProfile, 16),
            BinaryPrimitives.ReadUInt64BigEndian(File.ReadAllBytes(HeaderPath(handheld.Root, HandheldProfile)).AsSpan(0x138)));
        Assert.False(File.Exists(Path.Combine(handheld.Root, "content", HandheldProfile, "FFFE07D1", "Account")));
        Assert.False(destination.Prepare());
        Assert.Single(handheld.Node.Catalog.Snapshots(game));

        Write(destinationSave, [22]);
        // Windows Xenia rewrites the directory-save header as CON metadata
        // when the guest flushes the package.
        var windowsHeader = new byte[0xA000];
        "CON "u8.CopyTo(windowsHeader);
        BinaryPrimitives.WriteUInt32BigEndian(windowsHeader.AsSpan(0x340), 0x971a);
        BinaryPrimitives.WriteUInt32BigEndian(windowsHeader.AsSpan(0x344), 1);
        BinaryPrimitives.WriteUInt32BigEndian(windowsHeader.AsSpan(0x360), Convert.ToUInt32(Title, 16));
        BinaryPrimitives.WriteUInt64BigEndian(windowsHeader.AsSpan(0x371), Convert.ToUInt64(HandheldProfile, 16));
        "slot"u8.CopyTo(windowsHeader.AsSpan(0x971a));
        Write(HeaderPath(handheld.Root, HandheldProfile), windowsHeader);
        Assert.True(destination.Capture());
        await phone.Node.SyncWithAsync(handheld.Node.Catalog.DeviceId);
        Assert.True(source.Prepare());
        Assert.Equal(new byte[] { 22 }, File.ReadAllBytes(sourceSave));
        Assert.Equal(Convert.ToUInt64(PhoneProfile, 16),
            BinaryPrimitives.ReadUInt64BigEndian(File.ReadAllBytes(HeaderPath(phone.Root, PhoneProfile)).AsSpan(0x138)));
        Assert.Equal(new byte[] { 90 }, File.ReadAllBytes(localProfile));
        Assert.Empty(phone.Node.Catalog.Conflicts(game, includeMatchingGames: true));
    }

    [Fact]
    public async Task Independent_saves_keep_both_versions_and_do_not_replace_local_progress()
    {
        await using var node = TestNode.Create();
        var first = Path.Combine(node.Root, "first");
        var second = Path.Combine(node.Root, "second");
        var left = new Xbox360GameSave(first, Title, PhoneProfile, node.Node.Files, node.Node.Catalog, "game");
        var right = new Xbox360GameSave(second, Title, HandheldProfile, node.Node.Files, node.Node.Catalog, "game");
        Write(SavePath(first, PhoneProfile), [1]);
        Write(SavePath(second, HandheldProfile), [2]);
        Assert.True(left.Capture());
        Assert.Throws<IOException>(() => right.Prepare());
        Assert.Equal(new byte[] { 2 }, File.ReadAllBytes(SavePath(second, HandheldProfile)));
        Assert.Single(node.Node.Catalog.Conflicts("game"));
    }

    static string SavePath(string root, string profile)
        => Path.Combine(root, "content", profile, Title, "00000001", "slot", "progress.dat");

    static string HeaderPath(string root, string profile)
        => Path.Combine(root, "content", profile, Title, "Headers", "00000001", "slot.header");

    static void Write(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }
}
