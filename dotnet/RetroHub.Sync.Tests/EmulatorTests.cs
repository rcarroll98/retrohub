using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace RetroHub.Sync.Tests;

public sealed class EmulatorChoiceTests
{
    [Theory]
    [InlineData("gamecube", "Arm64", "Dolphin")]
    [InlineData("wii", "X64", "Dolphin")]
    [InlineData("rvz", "Arm64", "Dolphin")]
    [InlineData("ps2", "Arm64", "ArmsX2")]
    [InlineData("ps2", "X64", "Pcsx2")]
    [InlineData("ps2", "X86", "Pcsx2")]
    [InlineData("iso", "Arm64", "ArmsX2")]
    [InlineData("iso", "X64", "Pcsx2")]
    [InlineData("iso", "X86", "Pcsx2")]
    [InlineData("cso", "Arm64", "ArmsX2")]
    [InlineData("chd", "X64", "Pcsx2")]
    [InlineData("gba", "Arm64", "")]
    [InlineData("homebrew", "X64", "")]
    [InlineData("xbox", "Arm64", "Xbox")]
    [InlineData("xbox", "X64", "Xbox")]
    [InlineData("xbox", "X86", "")]
    [InlineData("xiso", "Arm64", "Xbox")]
    [InlineData("psp", "Arm64", "Ppsspp")]
    [InlineData("psp", "X64", "Ppsspp")]
    [InlineData("pbp", "Arm64", "Ppsspp")]
    public void GameCube_and_Wii_use_Dolphin_and_PlayStation_2_follows_the_processor(string system, string architecture, string expected)
    {
        var choice = EmulatorChoice.For(system, Enum.Parse<Architecture>(architecture));
        Assert.Equal(expected, choice?.ToString() ?? "");
    }

    [Theory]
    [InlineData("Demo.gcm", "gamecube")]
    [InlineData("Demo.wbfs", "wii")]
    [InlineData("something.iso", "ps2")]
    [InlineData("Demo.cso", "ps2")]
    [InlineData("Demo.chd", "ps2")]
    [InlineData("Demo.gba", "gba")]
    [InlineData("Demo.xiso", "xbox")]
    [InlineData("Demo.pbp", "psp")]
    [InlineData("Demo", "homebrew")]
    public void A_file_extension_becomes_the_system_name(string fileName, string system) =>
        Assert.Equal(system, EmulatorChoice.SystemForFile(fileName));

    [Theory]
    [InlineData("Zelda.iso", "gamecube", "gamecube", "Dolphin")]
    [InlineData("Zelda.iso", "ps2", "ps2", "ArmsX2")]
    [InlineData("Party.iso", "wii", "wii", "Dolphin")]
    [InlineData("Halo.iso", "xbox", "xbox", "Xbox")]
    [InlineData("Quest.gba", "gba", "gba", "")]
    [InlineData("Patapon.iso", "psp", "psp", "Ppsspp")]
    [InlineData("Zelda.iso", null, "ps2", "ArmsX2")]
    public void A_console_folder_names_the_system_before_the_file_extension(string file, string? console, string system, string engine)
    {
        var named = EmulatorChoice.SystemForFile(file, console);
        Assert.Equal(system, named);
        Assert.Equal(engine, EmulatorChoice.For(named, Architecture.Arm64)?.ToString() ?? "");
    }

    [Fact]
    public void Xbox_uses_xemu_on_windows_and_mac_arm64_and_hakuX_on_android()
    {
        Assert.Equal("xemu", EmulatorChoice.XboxCore(Architecture.Arm64, windows: false, macos: true));
        Assert.Equal("hakuX", EmulatorChoice.XboxCore(Architecture.Arm64, windows: false, macos: false));
        Assert.Equal("xemu", EmulatorChoice.XboxCore(Architecture.Arm64, windows: true, macos: false));
        Assert.Equal("xemu", EmulatorChoice.XboxCore(Architecture.X64, windows: true, macos: false));
        Assert.Null(EmulatorChoice.XboxCore(Architecture.X64, windows: false, macos: true));
        Assert.Null(EmulatorChoice.XboxCore(Architecture.X64, windows: false, macos: false));
        Assert.NotEqual("hakuX", EmulatorChoice.XboxCore(Architecture.Arm64, windows: false, macos: true));
        Assert.NotEqual("xemu", EmulatorChoice.XboxCore(Architecture.Arm64, windows: false, macos: false));
        Assert.NotEqual("hakuX", EmulatorChoice.XboxCore(Architecture.X64, windows: true, macos: false));
        if ((OperatingSystem.IsMacOS() || OperatingSystem.IsMacCatalyst())
            && RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
            Assert.Equal("xemu", EmulatorChoice.DisplayName(EmulatorEngine.Xbox));
        if (OperatingSystem.IsAndroid() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
            Assert.Equal("hakuX", EmulatorChoice.DisplayName(EmulatorEngine.Xbox));
    }

    [Theory]
    [InlineData("ps2")]
    [InlineData("iso")]
    public void A_PlayStation_2_catalog_entry_plays_from_an_iso_name(string system) =>
        Assert.Equal("Demo.iso", EmulatorChoice.PlayFileName("Demo", system));

    [Fact]
    public void A_missing_PS2_BIOS_directory_rejects_the_start()
    {
        var root = Directory.CreateTempSubdirectory("retrohub-emu-reject-").FullName;
        try
        {
            var game = Path.Combine(root, "game.iso");
            var save = Path.Combine(root, "saves");
            File.WriteAllBytes(game, [1, 2, 3]);
            Directory.CreateDirectory(save);
            Assert.Equal(
                "A PS2 BIOS directory is required.",
                EmulatorLaunch.Reject(EmulatorEngine.ArmsX2, game, (IntPtr)1, null, save));
            Assert.Equal(
                "A PS2 BIOS directory is required.",
                EmulatorLaunch.Reject(EmulatorEngine.Pcsx2, game, (IntPtr)1, Path.Combine(root, "missing-bios"), save));
            Assert.Null(EmulatorLaunch.Reject(EmulatorEngine.Dolphin, game, (IntPtr)1, null, save));
            Assert.Equal(
                "An Xbox BIOS directory is required.",
                EmulatorLaunch.Reject(EmulatorEngine.Xbox, game, (IntPtr)1, null, save));
            Assert.Null(EmulatorLaunch.Reject(EmulatorEngine.Xbox, game, (IntPtr)1, save, save));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}

public sealed class FolderLibraryTests
{
    [Fact]
    public void An_iso_in_the_gamecube_folder_is_gamecube_and_an_iso_in_the_ps2_folder_stays_ps2()
    {
        var root = Directory.CreateTempSubdirectory("retrohub-folders-").FullName;
        try
        {
            var gamecube = Path.Combine(root, "gamecube");
            var wii = Path.Combine(root, "wii");
            var ps2 = Path.Combine(root, "ps2");
            var bios = Path.Combine(ps2, "bios");
            var gba = Path.Combine(root, "gba");
            Directory.CreateDirectory(gamecube);
            Directory.CreateDirectory(wii);
            Directory.CreateDirectory(bios);
            Directory.CreateDirectory(gba);

            var gamecubeIso = Write(gamecube, "Zelda.iso", "gamecube-iso"u8.ToArray());
            var wiiIso = Write(wii, "Party.iso", "wii-iso"u8.ToArray());
            var ps2Iso = Write(ps2, "Shadow.iso", "ps2-iso"u8.ToArray());
            Write(bios, "SCPH.iso", "bios-iso"u8.ToArray());
            Write(gba, "Quest.gba", "gba-rom"u8.ToArray());
            var loose = Write(root, "Loose.iso", "loose-iso"u8.ToArray());
            File.WriteAllText(Path.Combine(gamecube, "note.txt"), "not a game");

            var roots = new ConsoleRoot[]
            {
                new("gamecube", gamecube),
                new("wii", wii),
                new("ps2", ps2),
                new("gba", gba)
            };
            Assert.Equal("gamecube", FolderLibrary.Attribute(gamecubeIso, roots));
            Assert.Equal(EmulatorEngine.Dolphin, EmulatorChoice.For(FolderLibrary.Attribute(gamecubeIso, roots), Architecture.Arm64));
            Assert.Equal("ps2", FolderLibrary.Attribute(ps2Iso, roots));
            Assert.Equal(EmulatorEngine.ArmsX2, EmulatorChoice.For(FolderLibrary.Attribute(ps2Iso, roots), Architecture.Arm64));
            Assert.Equal(EmulatorEngine.Pcsx2, EmulatorChoice.For(FolderLibrary.Attribute(ps2Iso, roots), Architecture.X64));
            Assert.Equal("wii", FolderLibrary.Attribute(wiiIso, roots));
            Assert.Equal(EmulatorEngine.Dolphin, EmulatorChoice.For(FolderLibrary.Attribute(wiiIso, roots), Architecture.Arm64));
            Assert.Equal("ps2", FolderLibrary.Attribute(loose, roots));

            using var catalog = Catalog.Open(Path.Combine(root, "retrohub.db"), Guid.NewGuid().ToString("N"), "mac");
            var hash = Convert.ToHexString(SHA256.HashData("gamecube-iso"u8.ToArray())).ToLowerInvariant();
            var zelda = catalog.AddLocalGame("Zelda", "ps2", hash, "gamecube-iso"u8.Length);
            var keep = catalog.AddLocalGame("Pocket", "gba", new string('b', 64), 12);
            FolderLibrary.Apply(catalog, roots, bios, [root]);

            var located = catalog.GameLocations().Single(game => game.Id == zelda);
            Assert.Equal("gamecube", located.SystemName);
            Assert.Equal(hash, located.RomHash);
            Assert.Equal(Path.GetFullPath(gamecubeIso), Path.GetFullPath(located.SourcePath!));
            Assert.Equal(EmulatorEngine.Dolphin, EmulatorChoice.For(located.SystemName, Architecture.Arm64));
            Assert.Equal("gba", catalog.Library().Single(game => game.Id == keep).SystemName);

            var library = catalog.Library();
            Assert.Equal("wii", library.Single(game => game.Title == "Party").SystemName);
            Assert.Equal(EmulatorEngine.Dolphin, EmulatorChoice.For("wii", Architecture.Arm64));
            var shadow = library.Single(game => game.Title == "Shadow");
            Assert.Equal("ps2", shadow.SystemName);
            Assert.Equal(EmulatorEngine.ArmsX2, EmulatorChoice.For(shadow.SystemName, Architecture.Arm64));
            Assert.Equal("gba", library.Single(game => game.Title == "Quest").SystemName);
            Assert.Null(EmulatorChoice.For("gba", Architecture.Arm64));
            Assert.Equal("ps2", library.Single(game => game.Title == "Loose").SystemName);
            Assert.DoesNotContain(library, game => game.Title == "SCPH");
            Assert.DoesNotContain(library, game => game.Title == "note");
            Assert.Equal(6, library.Count);

            catalog.SetSystemAndSource(zelda, "ps2", gamecubeIso);
            FolderLibrary.Apply(catalog, roots, bios, [root]);
            Assert.Equal("gamecube", catalog.Library().Single(game => game.Id == zelda).SystemName);
            Assert.Equal(6, catalog.Library().Count);
            Assert.Contains(catalog.Library(), game => game.Id == keep);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void An_iso_in_the_xbox_folder_selects_xbox_and_a_gamecube_iso_stays_dolphin()
    {
        var root = Directory.CreateTempSubdirectory("retrohub-xbox-").FullName;
        try
        {
            var xbox = Path.Combine(root, "xbox");
            var gamecube = Path.Combine(root, "gamecube");
            var xboxBios = Path.Combine(root, "xbox-bios");
            Directory.CreateDirectory(xbox);
            Directory.CreateDirectory(gamecube);
            Directory.CreateDirectory(xboxBios);
            var halo = Write(xbox, "Halo.iso", "xbox-iso"u8.ToArray());
            var zelda = Write(gamecube, "Zelda.iso", "gamecube-iso"u8.ToArray());
            Write(xboxBios, "firmware.iso", "firmware"u8.ToArray());
            var roots = new ConsoleRoot[]
            {
                new("xbox", xbox),
                new("gamecube", gamecube)
            };
            Assert.Equal("xbox", FolderLibrary.Attribute(halo, roots));
            Assert.Equal(EmulatorEngine.Xbox, EmulatorChoice.For(FolderLibrary.Attribute(halo, roots), Architecture.Arm64));
            Assert.Equal(EmulatorEngine.Xbox, EmulatorChoice.For(FolderLibrary.Attribute(halo, roots), Architecture.X64));
            Assert.Equal("gamecube", FolderLibrary.Attribute(zelda, roots));
            Assert.Equal(EmulatorEngine.Dolphin, EmulatorChoice.For(FolderLibrary.Attribute(zelda, roots), Architecture.Arm64));
            Assert.Equal(EmulatorEngine.Dolphin, EmulatorChoice.For(FolderLibrary.Attribute(zelda, roots), Architecture.X64));
            Assert.Null(EmulatorChoice.For("gba", Architecture.Arm64));

            using var catalog = Catalog.Open(Path.Combine(root, "retrohub.db"), Guid.NewGuid().ToString("N"), "mac");
            FolderLibrary.Apply(catalog, roots, null, [root], xboxBios);
            var library = catalog.Library();
            Assert.Equal("xbox", library.Single(game => game.Title == "Halo").SystemName);
            Assert.Equal("gamecube", library.Single(game => game.Title == "Zelda").SystemName);
            Assert.DoesNotContain(library, game => game.Title == "firmware");
            Assert.Equal(EmulatorEngine.Xbox, EmulatorChoice.For("xbox", Architecture.Arm64));
            Assert.Equal(EmulatorEngine.Dolphin, EmulatorChoice.For("gamecube", Architecture.Arm64));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void An_iso_in_the_psp_folder_selects_ppsspp_and_a_gamecube_iso_stays_dolphin()
    {
        var root = Directory.CreateTempSubdirectory("retrohub-psp-").FullName;
        try
        {
            var psp = Path.Combine(root, "psp");
            var gamecube = Path.Combine(root, "gamecube");
            var ps2 = Path.Combine(root, "ps2");
            Directory.CreateDirectory(psp);
            Directory.CreateDirectory(gamecube);
            Directory.CreateDirectory(ps2);
            var patapon = Write(psp, "Patapon.iso", "psp-iso"u8.ToArray());
            Write(psp, "Crush.cso", "psp-cso"u8.ToArray());
            Write(psp, "Homebrew.pbp", "psp-pbp"u8.ToArray());
            Write(psp, "Disc.chd", "psp-chd"u8.ToArray());
            var zelda = Write(gamecube, "Zelda.iso", "gamecube-iso"u8.ToArray());
            var shadow = Write(ps2, "Shadow.iso", "ps2-iso"u8.ToArray());
            var loose = Write(root, "Loose.iso", "loose-iso"u8.ToArray());
            var looseCso = Write(root, "Other.cso", "loose-cso"u8.ToArray());
            var roots = new ConsoleRoot[]
            {
                new("psp", psp),
                new("gamecube", gamecube),
                new("ps2", ps2)
            };
            Assert.Equal("psp", FolderLibrary.Attribute(patapon, roots));
            Assert.Equal(EmulatorEngine.Ppsspp, EmulatorChoice.For(FolderLibrary.Attribute(patapon, roots), Architecture.Arm64));
            Assert.Equal(EmulatorEngine.Ppsspp, EmulatorChoice.For(FolderLibrary.Attribute(patapon, roots), Architecture.X64));
            Assert.Equal("psp", EmulatorChoice.SystemForFile("Crush.cso", "psp"));
            Assert.Equal("psp", EmulatorChoice.SystemForFile("Homebrew.pbp", "psp"));
            Assert.Equal("psp", EmulatorChoice.SystemForFile("Disc.chd", "psp"));
            Assert.Equal("gamecube", FolderLibrary.Attribute(zelda, roots));
            Assert.Equal(EmulatorEngine.Dolphin, EmulatorChoice.For(FolderLibrary.Attribute(zelda, roots), Architecture.Arm64));
            Assert.Equal(EmulatorEngine.Dolphin, EmulatorChoice.For(FolderLibrary.Attribute(zelda, roots), Architecture.X64));
            Assert.Equal("ps2", FolderLibrary.Attribute(shadow, roots));
            Assert.Equal(EmulatorEngine.ArmsX2, EmulatorChoice.For(FolderLibrary.Attribute(shadow, roots), Architecture.Arm64));
            Assert.Equal("ps2", FolderLibrary.Attribute(loose, roots));
            Assert.Equal("ps2", EmulatorChoice.SystemForFile(Path.GetFileName(looseCso)));
            Assert.Equal("ps2", EmulatorChoice.SystemForFile("Loose.cso"));
            Assert.Equal("psp", EmulatorChoice.SystemForFile("Demo.pbp"));
            Assert.Null(EmulatorChoice.For("gba", Architecture.Arm64));
            Assert.Equal("PPSSPP", EmulatorChoice.DisplayName(EmulatorEngine.Ppsspp));

            using var catalog = Catalog.Open(Path.Combine(root, "retrohub.db"), Guid.NewGuid().ToString("N"), "mac");
            FolderLibrary.Apply(catalog, roots, null, [root]);
            var library = catalog.Library();
            Assert.Equal("psp", library.Single(game => game.Title == "Patapon").SystemName);
            Assert.Equal("psp", library.Single(game => game.Title == "Crush").SystemName);
            Assert.Equal("psp", library.Single(game => game.Title == "Homebrew").SystemName);
            Assert.Equal("psp", library.Single(game => game.Title == "Disc").SystemName);
            Assert.Equal("gamecube", library.Single(game => game.Title == "Zelda").SystemName);
            Assert.Equal("ps2", library.Single(game => game.Title == "Shadow").SystemName);
            Assert.Equal("ps2", library.Single(game => game.Title == "Loose").SystemName);
            Assert.Equal("ps2", library.Single(game => game.Title == "Other").SystemName);
            Assert.Equal(EmulatorEngine.Ppsspp, EmulatorChoice.For("psp", Architecture.Arm64));
            Assert.Equal(EmulatorEngine.Dolphin, EmulatorChoice.For("gamecube", Architecture.Arm64));
            var save = Path.Combine(root, "saves");
            Directory.CreateDirectory(save);
            Assert.Null(EmulatorLaunch.Reject(EmulatorEngine.Ppsspp, patapon, (IntPtr)1, null, save));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static string Write(string directory, string name, byte[] bytes)
    {
        var path = Path.Combine(directory, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }
}

public sealed class LibraryRemovalTests
{
    [Fact]
    public void A_removed_game_stays_out_of_the_library_while_its_file_remains()
    {
        var root = Directory.CreateTempSubdirectory("retrohub-remove-").FullName;
        try
        {
            var ps2 = Path.Combine(root, "ps2");
            var gamecube = Path.Combine(root, "gamecube");
            Directory.CreateDirectory(ps2);
            Directory.CreateDirectory(gamecube);
            var shadowBytes = "ps2-shadow"u8.ToArray();
            var partyBytes = "ps2-party"u8.ToArray();
            var shadow = Write(ps2, "Shadow.iso", shadowBytes);
            var party = Write(ps2, "Party.iso", partyBytes);
            var roots = new ConsoleRoot[] { new("ps2", ps2), new("gamecube", gamecube) };
            var db = Path.Combine(root, "retrohub.db");
            var device = Guid.NewGuid().ToString("N");
            string partyId;
            string save;

            using (var catalog = Catalog.Open(db, device, "mac"))
            {
                FolderLibrary.Apply(catalog, roots, null, [root]);
                var shadowId = catalog.Library().Single(game => game.Title == "Shadow").Id;
                partyId = catalog.Library().Single(game => game.Title == "Party").Id;
                save = new string('a', 64);
                var otherSave = new string('b', 64);
                var shadowParent = Guid.NewGuid().ToString("N");
                var shadowChild = Guid.NewGuid().ToString("N");
                var partySnap = Guid.NewGuid().ToString("N");
                var partyChild = Guid.NewGuid().ToString("N");
                catalog.NoteFile(save, 3);
                catalog.NoteFile(otherSave, 3);
                catalog.AddSnapshot(shadowParent, shadowId, save, catalog.DeviceId, null, DateTimeOffset.UnixEpoch);
                catalog.AddSnapshot(shadowChild, shadowId, save, catalog.DeviceId, shadowParent, DateTimeOffset.UnixEpoch.AddMinutes(1));
                catalog.AddSnapshot(partySnap, partyId, otherSave, catalog.DeviceId, null, DateTimeOffset.UnixEpoch);
                catalog.AddSnapshot(partyChild, partyId, otherSave, catalog.DeviceId, partySnap, DateTimeOffset.UnixEpoch.AddMinutes(1));

                Assert.True(catalog.RemoveGame(shadowId));
                Assert.False(catalog.RemoveGame(shadowId));
                Assert.False(catalog.RemoveGame("missing"));

                Assert.DoesNotContain(catalog.Library(), game => game.Id == shadowId || game.Title == "Shadow");
                Assert.Contains(catalog.Library(), game => game.Id == partyId);
                Assert.Empty(catalog.Snapshots(shadowId));
                var kept = catalog.Snapshots(partyId);
                Assert.Contains(kept, snap => snap.Id == partySnap && snap.ParentIds.Count == 0);
                Assert.Contains(kept, snap => snap.Id == partyChild && snap.ParentIds.Single() == partySnap);
                Assert.Contains(save, catalog.BuildManifest().Files);
                Assert.DoesNotContain(catalog.BuildManifest().Snapshots, snap => snap.GameId == shadowId);
                Assert.Contains(catalog.RemovedSources(), path => SamePath(path, shadow));
                Assert.Equal(shadowBytes, File.ReadAllBytes(shadow));
                Assert.Equal(partyBytes, File.ReadAllBytes(party));

                FolderLibrary.Apply(catalog, roots, null, [root]);
                Assert.DoesNotContain(catalog.Library(), game => game.Title == "Shadow");
                Assert.Contains(catalog.Library(), game => game.Id == partyId);
                Assert.Equal(shadowBytes, File.ReadAllBytes(shadow));

                var hash = Convert.ToHexString(SHA256.HashData(shadowBytes)).ToLowerInvariant();
                var orphan = catalog.AddLocalGame("Orphan", "ps2", hash, shadowBytes.Length);
                FolderLibrary.Apply(catalog, roots, null, [ps2]);
                Assert.True(string.IsNullOrWhiteSpace(catalog.GameLocations().Single(game => game.Id == orphan).SourcePath));
                Assert.DoesNotContain(catalog.Library(), game => game.Title == "Shadow");
                Assert.DoesNotContain(catalog.GameLocations(), game => SamePath(game.SourcePath, shadow));

                var marks = catalog.RemovedSources().Count;
                var loose = catalog.AddLocalGame("Loose", "homebrew", new string('c', 64), 4);
                Assert.True(catalog.RemoveGame(loose));
                Assert.Equal(marks, catalog.RemovedSources().Count);
                Assert.DoesNotContain(catalog.Library(), game => game.Title == "Loose");
                Assert.Equal(2, catalog.Snapshots(partyId).Count);
            }

            using (var catalog = Catalog.Open(db, device, "mac"))
            {
                FolderLibrary.Apply(catalog, roots, null);
                Assert.DoesNotContain(catalog.Library(), game => game.Title == "Shadow");
                Assert.Contains(catalog.Library(), game => game.Id == partyId);
                Assert.Equal(2, catalog.Snapshots(partyId).Count);
                Assert.Contains(catalog.RemovedSources(), path => SamePath(path, shadow));
                Assert.True(string.IsNullOrWhiteSpace(catalog.GameLocations().Single(game => game.Title == "Orphan").SourcePath));
                Assert.Equal(shadowBytes, File.ReadAllBytes(shadow));
                Assert.Equal(partyBytes, File.ReadAllBytes(party));
            }
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void A_removed_file_shows_again_from_another_console_folder_or_an_explicit_add()
    {
        var root = Directory.CreateTempSubdirectory("retrohub-restore-").FullName;
        try
        {
            var ps2 = Path.Combine(root, "ps2");
            var gamecube = Path.Combine(root, "gamecube");
            Directory.CreateDirectory(ps2);
            Directory.CreateDirectory(gamecube);
            var shadowBytes = "ps2-shadow"u8.ToArray();
            var shadow = Write(ps2, "Shadow.iso", shadowBytes);
            Write(ps2, "Party.iso", "ps2-party"u8.ToArray());
            var roots = new ConsoleRoot[] { new("ps2", ps2), new("gamecube", gamecube) };

            using var catalog = Catalog.Open(Path.Combine(root, "retrohub.db"), Guid.NewGuid().ToString("N"), "mac");
            FolderLibrary.Apply(catalog, roots, null);
            Assert.True(catalog.RemoveGame(catalog.Library().Single(game => game.Title == "Shadow").Id));

            FolderLibrary.Apply(catalog, roots, null, [ps2]);
            Assert.DoesNotContain(catalog.Library(), game => game.Title == "Shadow");
            Assert.Contains(catalog.Library(), game => game.Title == "Party");
            Assert.Equal(shadowBytes, File.ReadAllBytes(shadow));

            var copy = Path.Combine(gamecube, "Shadow.iso");
            File.Copy(shadow, copy);
            FolderLibrary.Apply(catalog, roots, null, [root]);
            var fromCube = catalog.GameLocations().Single(game => game.Title == "Shadow");
            Assert.Equal("gamecube", fromCube.SystemName);
            Assert.True(SamePath(fromCube.SourcePath, copy));
            Assert.DoesNotContain(catalog.GameLocations(), game => SamePath(game.SourcePath, shadow));
            Assert.Equal(shadowBytes, File.ReadAllBytes(shadow));
            Assert.Equal(shadowBytes, File.ReadAllBytes(copy));

            FolderLibrary.Apply(catalog, roots, null, [shadow]);
            FolderLibrary.Apply(catalog, roots, null, [shadow]);
            var shadows = catalog.GameLocations().Where(game => game.Title == "Shadow").ToList();
            Assert.Equal(2, shadows.Count);
            Assert.Contains(shadows, game => game.SystemName == "ps2" && SamePath(game.SourcePath, shadow));
            Assert.Contains(shadows, game => game.SystemName == "gamecube" && SamePath(game.SourcePath, copy));
            Assert.DoesNotContain(catalog.RemovedSources(), path => SamePath(path, shadow));
            Assert.Contains(catalog.Library(), game => game.Title == "Party");
            Assert.Equal(shadowBytes, File.ReadAllBytes(shadow));
            Assert.Equal(shadowBytes, File.ReadAllBytes(copy));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static bool SamePath(string? left, string right)
    {
        if (string.IsNullOrWhiteSpace(left))
            return false;
        var comparison = OperatingSystem.IsLinux() || OperatingSystem.IsAndroid()
            ? StringComparison.Ordinal
            : StringComparison.OrdinalIgnoreCase;
        return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), comparison);
    }

    private static string Write(string directory, string name, byte[] bytes)
    {
        var path = Path.Combine(directory, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }
}

public sealed class SaveCaptureTests
{
    [Fact]
    public void A_snapshot_is_taken_only_after_stop_returns_and_is_visible_to_sync()
    {
        var root = Directory.CreateTempSubdirectory("retrohub-emu-save-").FullName;
        try
        {
            var save = Path.Combine(root, "saves");
            Directory.CreateDirectory(save);
            var files = new FileStore(Path.Combine(root, "files"));
            using var catalog = Catalog.Open(Path.Combine(root, "retrohub.db"), Guid.NewGuid().ToString("N"), "mac");
            var rom = files.Import("homebrew"u8);
            var game = catalog.AddLocalGame("Demo", "gamecube", rom, files.Length(rom));
            var play = files.LinkForPlay(rom, EmulatorChoice.PlayFileName("Demo", "gamecube"));
            Assert.Equal("homebrew"u8.ToArray(), File.ReadAllBytes(play));
            Assert.EndsWith(".gcm", play);

            File.WriteAllText(Path.Combine(save, "early.sav"), "still-open");
            Assert.Throws<IOException>(() => SaveCapture.AfterStop(new BrokenEngine(), save, files, catalog, game, catalog.DeviceId));
            Assert.Empty(catalog.Snapshots(game));
            File.Delete(Path.Combine(save, "early.sav"));

            var first = SaveCapture.AfterStop(new ScriptedEngine(save, "card-1"), save, files, catalog, game, catalog.DeviceId);
            Assert.NotNull(first);
            using (var stored = files.Open(first))
            using (var zip = new ZipArchive(stored, ZipArchiveMode.Read))
            {
                var entry = Assert.Single(zip.Entries);
                using var reader = new StreamReader(entry.Open());
                Assert.Equal("card-1", reader.ReadToEnd());
            }
            var firstSnapshot = Assert.Single(catalog.Snapshots(game));
            Assert.Empty(firstSnapshot.ParentIds);
            Assert.Contains(first, catalog.BuildManifest().ContentHashes());

            File.WriteAllText(Path.Combine(save, "after.sav"), "too-late");
            using (var stored = files.Open(first))
            using (var zip = new ZipArchive(stored, ZipArchiveMode.Read))
                Assert.DoesNotContain(zip.Entries, entry => entry.Name == "after.sav");

            var second = SaveCapture.AfterStop(new ScriptedEngine(save, "card-2"), save, files, catalog, game, catalog.DeviceId);
            Assert.NotNull(second);
            Assert.NotEqual(first, second);
            var snapshots = catalog.Snapshots(game);
            Assert.Equal(2, snapshots.Count);
            Assert.Equal(firstSnapshot.Id, Assert.Single(snapshots[1].ParentIds));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Archive_stores_nested_save_names_and_skips_a_file_that_cannot_be_read()
    {
        var root = Directory.CreateTempSubdirectory("retrohub-archive-").FullName;
        try
        {
            var save = Path.Combine(root, "saves");
            var nested = Path.Combine(save, "GC", "USA", "Card A");
            Directory.CreateDirectory(nested);
            File.WriteAllText(Path.Combine(nested, "card.sav"), "card-1");
            File.WriteAllBytes(Path.Combine(save, "empty.raw"), []);
            var lockedPath = Path.Combine(save, "locked.sav");
            File.WriteAllText(lockedPath, "nope");
            using (new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                File.WriteAllText(Path.Combine(root, "outside.sav"), "no");
                var files = new FileStore(Path.Combine(root, "files"));
                var hash = SaveFolder.Archive(save, files);
                Assert.NotNull(hash);
                using var stored = files.Open(hash!);
                using var zip = new ZipArchive(stored, ZipArchiveMode.Read);
                var names = zip.Entries.Select(entry => entry.FullName).OrderBy(name => name, StringComparer.Ordinal).ToArray();
                Assert.Equal(new[] { "GC/USA/Card A/card.sav", "empty.raw" }, names);
                var entry = zip.GetEntry("GC/USA/Card A/card.sav");
                Assert.NotNull(entry);
                using var reader = new StreamReader(entry.Open());
                Assert.Equal("card-1", reader.ReadToEnd());
                Assert.Equal(0, zip.GetEntry("empty.raw")!.Length);
            }
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void An_empty_save_directory_does_not_create_a_snapshot()
    {
        var root = Directory.CreateTempSubdirectory("retrohub-emu-empty-").FullName;
        try
        {
            var save = Path.Combine(root, "saves");
            Directory.CreateDirectory(save);
            var files = new FileStore(Path.Combine(root, "files"));
            using var catalog = Catalog.Open(Path.Combine(root, "retrohub.db"), Guid.NewGuid().ToString("N"), "mac");
            var game = catalog.AddLocalGame("Demo", "ps2", new string('a', 64), 1);
            Assert.Null(SaveCapture.AfterStop(new SilentEngine(), save, files, catalog, game, catalog.DeviceId));
            Assert.Empty(catalog.Snapshots(game));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(root, true);
        }
    }

    private sealed class ScriptedEngine(string directory, string text) : IEmulatorControl
    {
        public void Stop() => File.WriteAllText(Path.Combine(directory, "card.sav"), text);
    }

    private sealed class SilentEngine : IEmulatorControl
    {
        public void Stop()
        {
        }
    }

    private sealed class BrokenEngine : IEmulatorControl
    {
        public void Stop() => throw new IOException("still open");
    }
}

public sealed class EmulatorNativeTests
{
    private static readonly object Gate = new();

    public EmulatorNativeTests() => EnsureLibrary();

    [Fact]
    public void Dolphin_start_fails_clearly_until_the_engine_is_linked()
    {
        using var paths = CreatePaths();
        using var session = EmulatorSession.Create(EmulatorEngine.Dolphin);
        Assert.False(session.Start(paths.Game, (IntPtr)1, null, paths.Save));
        Assert.Equal("Dolphin is not linked into this build.", session.LastError);
        session.Pause();
        session.Stop();

        var handle = EmuLibrary.Create((int)EmulatorEngine.Dolphin);
        try
        {
            Assert.False(EmuLibrary.Start(handle, paths.Game, IntPtr.Zero, null, paths.Save, 3));
            Assert.Equal("A native surface is required.", EmuLibrary.ReadError());
        }
        finally
        {
            EmuLibrary.Destroy(handle);
        }
    }

    [Fact]
    public void ARMSX2_requires_a_BIOS_directory_and_then_reports_that_it_is_not_linked()
    {
        using var paths = CreatePaths();
        using var missing = EmulatorSession.Create(EmulatorEngine.ArmsX2);
        Assert.False(missing.Start(paths.Game, (IntPtr)1, null, paths.Save));
        Assert.Equal("A PS2 BIOS directory is required.", missing.LastError);
        var handle = EmuLibrary.Create((int)EmulatorEngine.ArmsX2);
        try
        {
            Assert.False(EmuLibrary.Start(handle, paths.Game, (IntPtr)1, null, paths.Save, 3));
            Assert.Equal("A PS2 BIOS directory is required.", EmuLibrary.ReadError());
        }
        finally
        {
            EmuLibrary.Destroy(handle);
        }

        using var session = EmulatorSession.Create(EmulatorEngine.ArmsX2);
        Assert.False(session.Start(paths.Game, (IntPtr)1, paths.Bios, paths.Save));
        Assert.Equal("ARMSX2 is not linked into this build.", session.LastError);
    }

    [Fact]
    public void PCSX2_reports_that_it_is_not_linked_when_a_BIOS_directory_is_present()
    {
        using var paths = CreatePaths();
        using var session = EmulatorSession.Create(EmulatorEngine.Pcsx2);
        Assert.False(session.Start(paths.Game, IntPtr.Zero, paths.Bios, paths.Save));
        Assert.Equal("A native surface is required.", session.LastError);
        Assert.False(session.Start(paths.Game, (IntPtr)1, paths.Bios, paths.Save));
        Assert.Equal("PCSX2 is not linked into this build.", session.LastError);
    }

    [Fact]
    public void Xbox_start_requires_a_BIOS_directory_and_then_reports_that_the_core_is_not_linked()
    {
        using var paths = CreatePaths();
        using var missing = EmulatorSession.Create(EmulatorEngine.Xbox);
        Assert.False(missing.Start(paths.Game, (IntPtr)1, null, paths.Save));
        Assert.Equal("An Xbox BIOS directory is required.", missing.LastError);

        var expected = RuntimeInformation.ProcessArchitecture == Architecture.Arm64
            ? OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || OperatingSystem.IsMacCatalyst()
                ? "xemu is not linked into this build."
                : "hakuX is not linked into this build."
            : OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64
                ? "xemu is not linked into this build."
                : "No Xbox core is linked for this host.";
        using var session = EmulatorSession.Create(EmulatorEngine.Xbox);
        Assert.False(session.Start(paths.Game, (IntPtr)1, paths.Bios, paths.Save));
        Assert.Equal(expected, session.LastError);
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsMacCatalyst())
            Assert.NotEqual("hakuX is not linked into this build.", session.LastError);
        if (OperatingSystem.IsAndroid())
            Assert.NotEqual("xemu is not linked into this build.", session.LastError);
        if (OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64)
            Assert.NotEqual("hakuX is not linked into this build.", session.LastError);
    }

    [Fact]
    public void PPSSPP_start_fails_clearly_until_the_engine_is_linked()
    {
        using var paths = CreatePaths();
        using var session = EmulatorSession.Create(EmulatorEngine.Ppsspp);
        Assert.False(session.Start(paths.Game, (IntPtr)1, null, paths.Save));
        Assert.Equal("PPSSPP is not linked into this build.", session.LastError);
        session.Pause();
        session.Stop();
    }

    [Fact]
    public void An_unknown_engine_is_rejected_by_the_library()
    {
        var handle = EmuLibrary.Create(99);
        Assert.Equal(IntPtr.Zero, handle);
        Assert.Equal("Unknown emulator.", EmuLibrary.ReadError());
    }

    [Fact]
    public void A_missing_library_explains_where_the_picture_is_drawn()
    {
        var message = EmulatorSession.LibraryLoadError();
        Assert.Contains("not loaded", message, StringComparison.Ordinal);
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsMacCatalyst())
            Assert.Contains("native arm64 library", message, StringComparison.Ordinal);
    }

    private static TempPaths CreatePaths()
    {
        var root = Directory.CreateTempSubdirectory("retrohub-emu-native-").FullName;
        var game = Path.Combine(root, "game.bin");
        var save = Path.Combine(root, "saves");
        var bios = Path.Combine(root, "bios");
        File.WriteAllBytes(game, [9]);
        Directory.CreateDirectory(save);
        Directory.CreateDirectory(bios);
        return new TempPaths(root, game, save, bios);
    }

    private static void EnsureLibrary()
    {
        lock (Gate)
        {
            var root = RepoRoot();
            var source = Path.Combine(root, "native", "src", "retrohub_emu.c");
            var header = Path.Combine(root, "native", "include");
            var output = Path.Combine(root, "native", "build", "libretrohub_emu.dylib");
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            var sourceTime = File.GetLastWriteTimeUtc(source);
            if (File.Exists(output) && File.GetLastWriteTimeUtc(output) >= sourceTime)
                return;
            var compile = new System.Diagnostics.ProcessStartInfo("cc")
            {
                RedirectStandardError = true,
                UseShellExecute = false
            };
            compile.ArgumentList.Add("-dynamiclib");
            compile.ArgumentList.Add("-fPIC");
            compile.ArgumentList.Add("-fno-stack-protector");
            compile.ArgumentList.Add("-Wall");
            compile.ArgumentList.Add("-Wextra");
            compile.ArgumentList.Add("-Werror");
            compile.ArgumentList.Add("-I");
            compile.ArgumentList.Add(header);
            compile.ArgumentList.Add("-DRH_EMU_BUILD");
            compile.ArgumentList.Add("-o");
            compile.ArgumentList.Add(output);
            compile.ArgumentList.Add(source);
            using var process = System.Diagnostics.Process.Start(compile) ?? throw new InvalidOperationException("cc did not start.");
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0)
                throw new InvalidOperationException(error);
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "native", "src", "retrohub_emu.c")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("The RetroHub native directory was not found.");
    }

    private sealed class TempPaths(string root, string game, string save, string bios) : IDisposable
    {
        public string Game { get; } = game;
        public string Save { get; } = save;
        public string Bios { get; } = bios;
        public void Dispose() => Directory.Delete(root, true);
    }
}
