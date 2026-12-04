using System.IO.Compression;
using System.Text.Json;

namespace RetroHub.Sync.Tests;

public sealed class BiosSyncTests
{
    [Fact]
    public async Task Bios_transfers_both_ways_without_automatic_rom_downloads_and_never_enters_game_library()
    {
        await using var pc = TestNode.Create(autoDownloadGames: false);
        await using var phone = TestNode.Create(autoDownloadGames: false);
        string ps2 = Path.Combine(pc.Root, "bios"); Directory.CreateDirectory(ps2);
        byte[] rom = new byte[4 * 1024 * 1024]; Random.Shared.NextBytes(rom);
        File.WriteAllBytes(Path.Combine(ps2, "PS2.bin"), rom);
        File.WriteAllBytes(Path.Combine(ps2, "PS2.nvm"), new byte[1024]);
        var a = BiosSync.Publish(pc.Node.Catalog, pc.Node.Files, "ps2", ps2)!;
        Assert.Equal(a.ContentHash, BiosSync.Publish(pc.Node.Catalog, pc.Node.Files, "ps2", ps2)!.ContentHash);
        string xbox = Path.Combine(phone.Root, "bios"); Directory.CreateDirectory(xbox);
        File.WriteAllBytes(Path.Combine(xbox, "flash.bin"), new byte[256 * 1024]);
        File.WriteAllBytes(Path.Combine(xbox, "mcpx.bin"), new byte[512]);
        File.WriteAllBytes(Path.Combine(xbox, "eeprom.bin"), new byte[512]);
        File.WriteAllBytes(Path.Combine(xbox, "xbox_hdd.qcow2"), new byte[1024]);
        var b = BiosSync.Publish(phone.Node.Catalog, phone.Node.Files, "xbox", xbox)!;
        await TestNode.Pair(pc, phone);
        await pc.Node.SyncWithAsync(phone.Node.Catalog.DeviceId);
        Assert.True(phone.Node.Files.Contains(a.ContentHash)); Assert.True(pc.Node.Files.Contains(b.ContentHash));
        Assert.Equal(2, phone.Node.Catalog.BiosPackages().Count);
        Assert.Empty(phone.Node.Catalog.Library());
        string path = BiosSync.InstallAvailable(phone.Node.Catalog, phone.Node.Files, "ps2", Path.Combine(phone.Root, "received"))!;
        Assert.Equal(rom, File.ReadAllBytes(Path.Combine(path, "PS2.bin")));
        Assert.Single(Directory.GetFiles(path));
        string received = BiosSync.InstallAvailable(pc.Node.Catalog, pc.Node.Files, "xbox", Path.Combine(pc.Root, "received"))!;
        Assert.Equal(2, Directory.GetFiles(received).Length);
        Assert.False(File.Exists(Path.Combine(received, "eeprom.bin")));
        string json = JsonSerializer.Serialize(pc.Node.Catalog.BuildManifest(), JsonOptions.Value);
        Assert.DoesNotContain(ps2.Replace("\\", "\\\\"), json);
        await phone.Node.SyncWithAsync(pc.Node.Catalog.DeviceId);
        Assert.Equal(2, pc.Node.Catalog.BiosPackages().Count);
        Assert.Equal(path, BiosSync.InstallAvailable(phone.Node.Catalog, phone.Node.Files, "ps2", Path.Combine(phone.Root, "received")));
    }

    [Theory]
    [InlineData("../escape.bin")]
    [InlineData("/escape.bin")]
    [InlineData("C:/escape.bin")]
    [InlineData("nested\\escape.bin")]
    [InlineData("eeprom.bin")]
    [InlineData("disk.qcow2")]
    public async Task Incoming_package_cannot_escape_or_install_machine_state(string name)
    {
        await using var node = TestNode.Create();
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, true))
        {
            using var entry = archive.CreateEntry(name).Open(); entry.Write(new byte[512]);
        }
        var bytes = output.ToArray();
        var package = new BiosPackage { System = "xbox", ContentHash = node.Node.Files.Import(bytes), Size = bytes.Length };
        Assert.Throws<InvalidDataException>(() => BiosSync.Import(new() { Bios = [package] }, node.Node.Catalog, node.Node.Files));
        Assert.Empty(node.Node.Catalog.BiosPackages());
    }

    [Fact]
    public async Task Old_manifests_default_to_no_bios_and_unpaired_devices_cannot_read_bios()
    {
        var old = JsonSerializer.Deserialize<ManifestDocument>("{\"deviceId\":\"old\"}", JsonOptions.Value)!;
        Assert.Empty(old.Bios);
        await using var host = TestNode.Create(); await using var stranger = TestNode.Create();
        string folder = Path.Combine(host.Root, "bios"); Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "PS2.bin"), new byte[4096]);
        var package = BiosSync.Publish(host.Node.Catalog, host.Node.Files, "ps2", folder)!;
        await Assert.ThrowsAsync<PeerException>(() => stranger.Node.DownloadAsync("127.0.0.1", host.Node.Port, package.ContentHash));
        Assert.False(stranger.Node.Files.Contains(package.ContentHash));
    }
}
