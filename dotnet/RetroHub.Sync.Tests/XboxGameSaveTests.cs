using System.Buffers.Binary;
using System.IO.Compression;

namespace RetroHub.Sync.Tests;

public sealed class XboxGameSaveTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "retrohub-xbox-test-" + Guid.NewGuid().ToString("N"));
    public XboxGameSaveTests() => Directory.CreateDirectory(root);
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    static void LE(byte[] b, int i, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(i), value);
    static void BE(byte[] b, int i, uint value) => BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(i), value);
    static void BE64(byte[] b, int i, ulong value) => BinaryPrimitives.WriteUInt64BigEndian(b.AsSpan(i), value);
    string Game()
    {
        var b = new byte[4096]; "XBEH"u8.CopyTo(b); LE(b, 0x104, 0x10000); LE(b, 0x118, 0x10200); LE(b, 0x208, 0x12345678);
        string path = Path.Combine(root, "default.xbe"); File.WriteAllBytes(path, b); return path;
    }
    string Disk()
    {
        const int c = 65536;
        byte[] b = new byte[c * 4]; BE(b, 0, 0x514649fb); BE(b, 4, 3); BE(b, 20, 16); BE64(b, 24, 8UL * 1024 * 1024 * 1024);
        BE(b, 36, 16); BE64(b, 40, c); BE64(b, 48, c * 2); BE(b, 56, 1); BE(b, 96, 4); BE(b, 100, 104);
        BE64(b, c * 2, c * 3); for (int i = 0; i < 4; i++) BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(c * 3 + i * 2), 1);
        string path = Path.Combine(root, Guid.NewGuid() + ".qcow2"); File.WriteAllBytes(path, b);
        using var disk = new XboxDisk(path, true);
        byte[] header = new byte[4096]; "FATX"u8.CopyTo(header); LE(header, 8, 32); LE(header, 12, 1);
        disk.Write(0xabe80000, header);
        byte[] fat = new byte[4096]; LE(fat, 0, 0xfffffff8); LE(fat, 4, 0xffffffff); disk.Write(0xabe81000, fat);
        long max = 0x1312d6000L / 16384 + 1;
        long data = 0xabe81000 + (max * 4 + 4095) / 4096 * 4096;
        byte[] dir = new byte[16384]; Array.Fill(dir, (byte)255); disk.Write(data, dir);
        return path;
    }
    [Fact]
    public void Qcow_fatx_transfer_replaces_only_selected_game_and_grows_files()
    {
        string diskPath = Disk();
        var other = new Dictionary<string, byte[]> { ["UDATA/87654321/save.dat"] = [9,8,7] };
        XboxGameSave.ImportDisk(diskPath, "87654321", other);
        var first = new Dictionary<string, byte[]> { ["UDATA/12345678/slot/save.dat"] = [1,2,3], ["TDATA/12345678/config"] = [4] };
        XboxGameSave.ImportDisk(diskPath, "12345678", first);
        var second = new Dictionary<string, byte[]> { ["UDATA/12345678/slot/new.dat"] = Enumerable.Range(0, 170000).Select(i => (byte)i).ToArray() };
        XboxGameSave.ImportDisk(diskPath, "12345678", second);
        using var disk = new XboxDisk(diskPath, false); var volume = new XboxFatx(disk);
        var actual = volume.Export("12345678"); Assert.Single(actual); Assert.Equal(second.Values.Single(), actual.Values.Single());
        Assert.Equal(other.Values.Single(), volume.Export("87654321").Values.Single());
        Assert.NotEmpty(Directory.GetFiles(root, "*.save-backup-*"));
    }
    [Fact]
    public void Failed_disk_import_retains_original_bytes()
    {
        string disk = Disk(); byte[] original = File.ReadAllBytes(disk);
        Assert.Throws<InvalidDataException>(() => XboxGameSave.ImportDisk(disk, "12345678", new Dictionary<string, byte[]> { ["UDATA/12345678/../escape"] = [1] }));
        Assert.Equal(original, File.ReadAllBytes(disk)); Assert.Empty(Directory.GetFiles(root, "*.incoming-*"));
    }
    [Fact]
    public void Android_normal_save_round_trip_is_deterministic_and_excludes_machine_files()
    {
        string game = Game(), source = Path.Combine(root, "source"), dest = Path.Combine(root, "dest");
        string save = Path.Combine(source, "Partition1", "UDATA", "12345678", "slot"); Directory.CreateDirectory(save); Directory.CreateDirectory(dest);
        File.WriteAllBytes(Path.Combine(save, "progress.dat"), [1,2,3]); File.WriteAllText(Path.Combine(source, "eeprom.bin"), "private");
        var files = new FileStore(Path.Combine(root, "files"));
        using var catalog = Catalog.Open(Path.Combine(root, "catalog.db"), "device", "test");
        string hash = XboxGameSave.Capture(game, source, true, files, catalog, "game", "device")!;
        Assert.Equal(hash, XboxGameSave.Capture(game, source, true, files, catalog, "game", "device"));
        Assert.Single(catalog.Snapshots("game"));
        Assert.True(XboxGameSave.RestoreLatest(game, dest, null, true, files, catalog, "game"));
        Assert.Equal(new byte[] {1,2,3}, File.ReadAllBytes(Path.Combine(dest, "Partition1", "UDATA", "12345678", "slot", "progress.dat")));
        Assert.False(File.Exists(Path.Combine(dest, "eeprom.bin")));
        Assert.False(XboxGameSave.RestoreLatest(game, dest, null, true, files, catalog, "game"));
    }
    [Fact]
    public async Task Paired_peers_transfer_normal_saves_between_android_folder_and_xemu_disk()
    {
        await using var phone = TestNode.Create(); await using var pc = TestNode.Create(); await TestNode.Pair(phone, pc);
        string game = Game(), phoneSave = Path.Combine(root, "phone"), pcSave = Path.Combine(root, "pc");
        string slot = Path.Combine(phoneSave, "Partition1", "UDATA", "12345678", "slot"); Directory.CreateDirectory(slot); Directory.CreateDirectory(pcSave);
        File.WriteAllBytes(Path.Combine(slot, "progress"), [1,2,3]);
        using var rom = File.OpenRead(game); string romHash = phone.Node.Files.Import(rom);
        string gameId = phone.Node.Catalog.AddLocalGame("Test", "xbox", romHash, new FileInfo(game).Length);
        string hash = XboxGameSave.Capture(game, phoneSave, true, phone.Node.Files, phone.Node.Catalog, gameId, phone.Node.Catalog.DeviceId)!;
        await pc.Node.SyncWithAsync(phone.Node.Catalog.DeviceId);
        string disk = Disk(); File.WriteAllText(Path.Combine(pcSave, "xemu.toml"), "[sys.files]\nhdd_path = \"" + disk.Replace("\\", "\\\\") + "\"\n");
        Assert.True(XboxGameSave.RestoreLatest(game, pcSave, null, false, pc.Node.Files, pc.Node.Catalog, gameId));
        var updated = new Dictionary<string, byte[]> { ["UDATA/12345678/slot/progress"] = [4,5,6,7] };
        XboxGameSave.ImportDisk(disk, "12345678", updated);
        string pcHash = XboxGameSave.Capture(game, pcSave, false, pc.Node.Files, pc.Node.Catalog, gameId, pc.Node.Catalog.DeviceId)!;
        Assert.NotEqual(hash, pcHash); await phone.Node.SyncWithAsync(pc.Node.Catalog.DeviceId);
        Assert.Empty(phone.Node.Catalog.Conflicts(gameId));
        Assert.True(XboxGameSave.RestoreLatest(game, phoneSave, null, true, phone.Node.Files, phone.Node.Catalog, gameId));
        Assert.Equal(new byte[] {4,5,6,7}, File.ReadAllBytes(Path.Combine(slot, "progress")));
        Assert.NotEmpty(phone.Node.Catalog.Replicas(phone.Node.Catalog.SingleTip(gameId)!));
        File.Delete(Path.Combine(slot, "progress"));
        Assert.NotNull(XboxGameSave.Capture(game, phoneSave, true, phone.Node.Files, phone.Node.Catalog, gameId, phone.Node.Catalog.DeviceId));
        await pc.Node.SyncWithAsync(phone.Node.Catalog.DeviceId);
        Assert.True(XboxGameSave.RestoreLatest(game, pcSave, null, false, pc.Node.Files, pc.Node.Catalog, gameId));
        using var emptyDisk = new XboxDisk(disk, false); Assert.Empty(new XboxFatx(emptyDisk).Export("12345678"));
    }
    [Fact]
    public void Conflict_selection_keeps_both_histories_and_creates_one_tip()
    {
        using var catalog = Catalog.Open(Path.Combine(root, "conflict.db"), "device", "test");
        catalog.AddSnapshot("phone", "game", new string('a', 64), "phone", null, DateTimeOffset.UtcNow);
        catalog.AddSnapshot("pc", "game", new string('b', 64), "pc", null, DateTimeOffset.UtcNow);
        Assert.Single(catalog.Conflicts("game"));
        string resolved = catalog.ResolveSaveConflict("game", "phone");
        Assert.Equal(resolved, catalog.SingleTip("game")); Assert.Empty(catalog.Conflicts("game"));
        var result = catalog.Snapshots("game").Single(s => s.Id == resolved);
        Assert.Equal(new string('a', 64), result.ContentHash); Assert.Equal(2, result.ParentIds.Count);
        Assert.Equal(3, catalog.Snapshots("game").Count);
    }
    [Fact]
    public void Archive_for_another_title_is_rejected_before_writing()
    {
        string game = Game(), dest = Path.Combine(root, "dest"); Directory.CreateDirectory(dest);
        var files = new FileStore(Path.Combine(root, "files")); using var catalog = Catalog.Open(Path.Combine(root, "catalog.db"), "device", "test");
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true)) { using var output = zip.CreateEntry("retrohub-xbox-save-v1/UDATA/87654321/save.dat").Open(); output.WriteByte(1); }
        memory.Position = 0; string hash = files.Import(memory); catalog.AddSnapshot("bad", "game", hash, "peer", null, DateTimeOffset.UtcNow);
        Assert.Throws<InvalidDataException>(() => XboxGameSave.RestoreLatest(game, dest, null, true, files, catalog, "game"));
        Assert.Empty(Directory.EnumerateFileSystemEntries(dest));
    }
}
