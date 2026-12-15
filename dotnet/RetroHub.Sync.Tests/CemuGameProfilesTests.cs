namespace RetroHub.Sync.Tests;

public sealed class CemuGameProfilesTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("retrohub-cemu-profiles-").FullName;
    public void Dispose() => Directory.Delete(root, true);

    [Fact]
    public void BundledDefaultsUseNativeLookupAndPreserveUserProfiles()
    {
        var system = Path.Combine(root, "system");
        var profileRoot = Directory.CreateDirectory(Path.Combine(system, "Cemu", "gameProfiles")).FullName;
        const string title = "0005000010110e00.ini"; // upstream has capitals in this filename
        var custom = Path.Combine(profileRoot, title);
        File.WriteAllText(custom, "[CPU]\ncpuMode = Interpreter");
        var defaults = Directory.CreateDirectory(Path.Combine(profileRoot, "default")).FullName;
        var locallyEdited = Path.Combine(defaults, "0005000010106100.ini");
        File.WriteAllText(locallyEdited, "[Graphics]\naccurateShaderMul = true");
        CemuGameProfiles.Prepare(system, root, directAndroid: false);
        var shipped = Path.Combine(defaults, title);
        Assert.Contains("cpuMode = Singlecore-Recompiler", File.ReadAllText(shipped));
        Assert.Contains("Interpreter", File.ReadAllText(custom));
        Assert.Contains("true", File.ReadAllText(locallyEdited));
        Assert.All(Directory.EnumerateFiles(defaults, "*.ini"), f => Assert.Equal(Path.GetFileName(f).ToLowerInvariant(), Path.GetFileName(f)));
        var written = File.GetLastWriteTimeUtc(shipped);
        CemuGameProfiles.Prepare(system, root, directAndroid: true);
        Assert.Equal(written, File.GetLastWriteTimeUtc(shipped));
    }

    [Fact]
    public void SystemFolderResolutionMatchesBothCoreFrontends()
    {
        Assert.Equal(Path.Combine(root, "Cemu"), CemuGameProfiles.DataDirectory(null, root, true));
        Assert.Equal(Path.Combine(root, "Cemu"), CemuGameProfiles.DataDirectory(null, root, false));
        Assert.Equal(root, CemuGameProfiles.DataDirectory(root, root, true));
        var child = Directory.CreateDirectory(Path.Combine(root, "Cemu")).FullName;
        Assert.Equal(child, CemuGameProfiles.DataDirectory(root, root, true));
        Assert.Equal(child, CemuGameProfiles.DataDirectory(child, root, false));
        File.WriteAllText(Path.Combine(root, "keys.txt"), "");
        Assert.Equal(root, CemuGameProfiles.DataDirectory(root, root, true));
        Assert.Equal(root, CemuGameProfiles.DataDirectory(root, root, false));
    }

    [Fact]
    public void DefaultProfilesAloneAreNeverAnInGameSave()
    {
        var saves = Path.Combine(root, "saves");
        CemuGameProfiles.Prepare(null, saves, true);
        var files = new FileStore(Path.Combine(root, "files"));
        Assert.Null(SaveFolder.Archive(saves, files));
    }
}
