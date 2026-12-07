namespace RetroHub.Sync.Tests;

public sealed class PortableStateCandidatesTests
{
    private const string Pc = "b7bc88fd879689f6ddb27e2c669436b07ce2da255c44b4de17ce285c7e794707";
    private const string Phone = "56422eff167ac4aed4802823d9d4325e83f8931b83478fb63b2a5f17d89f97ef";

    [Theory]
    [InlineData(EmulatorEngine.Dolphin, "6d678c11d18fafc11deeb3586db9ad0b27a815e140dfd7d3dce463f90140a52e", EmulatorEngine.Dolphin, "0ce7967d84affbc1e83dc9d03c49576df2efbc996ac6b02f69425d02c8a9e38b")]
    [InlineData(EmulatorEngine.Pcsx2, "db7bff7448fc09b386fb3e2a0e584ccdec85c2bc2949b88375eeb259e255ad9a", EmulatorEngine.ArmsX2, Phone)]
    [InlineData(EmulatorEngine.ArmsX2, Phone, EmulatorEngine.Pcsx2, "db7bff7448fc09b386fb3e2a0e584ccdec85c2bc2949b88375eeb259e255ad9a")]
    [InlineData(EmulatorEngine.Pcsx2, Pc, EmulatorEngine.ArmsX2, Phone)]
    [InlineData(EmulatorEngine.ArmsX2, Phone, EmulatorEngine.Pcsx2, Pc)]
    [InlineData(EmulatorEngine.Ppsspp, "8616373ee36a925fd36353497ceb6ca01b5612a218d8fd3e9c09b0d241a123b0", EmulatorEngine.Ppsspp, "f24686e1ca70e916c682dc3b1443fd384766dc300634b61fe6cdf10203e86da4")]
    [InlineData(EmulatorEngine.Ppsspp, "f24686e1ca70e916c682dc3b1443fd384766dc300634b61fe6cdf10203e86da4", EmulatorEngine.Ppsspp, "8616373ee36a925fd36353497ceb6ca01b5612a218d8fd3e9c09b0d241a123b0")]
    [InlineData(EmulatorEngine.Ppsspp, "8a5a960441d3ff0ae6958a1547e5e704296c1eb2b655d4e4deed301f01509bee", EmulatorEngine.Ppsspp, "f24686e1ca70e916c682dc3b1443fd384766dc300634b61fe6cdf10203e86da4")]
    [InlineData(EmulatorEngine.Ppsspp, "8a5a960441d3ff0ae6958a1547e5e704296c1eb2b655d4e4deed301f01509bee", EmulatorEngine.Ppsspp, "817e5cb5088b00163d726756140ddb661b6cede2b2550362e69aad2cd481067f")]
    [InlineData(EmulatorEngine.Dolphin, "c6ebd623c6a00e1aa3e735d177fdfd07af7c62d38dec987784bdd04705f4fe91", EmulatorEngine.Dolphin, "0ce7967d84affbc1e83dc9d03c49576df2efbc996ac6b02f69425d02c8a9e38b")]
    [InlineData(EmulatorEngine.Dolphin, "0ce7967d84affbc1e83dc9d03c49576df2efbc996ac6b02f69425d02c8a9e38b", EmulatorEngine.Dolphin, "c6ebd623c6a00e1aa3e735d177fdfd07af7c62d38dec987784bdd04705f4fe91")]
    public async Task Candidates_sync_both_ways_and_require_manual_restore(
        EmulatorEngine target, string build, EmulatorEngine source, string sourceBuild)
    {
        await using var left = TestNode.Create();
        await using var right = TestNode.Create();
        await TestNode.Pair(left, right);
        var aEngine = new TestEmulator(source, sourceBuild, [1, 3, 5]);
        var bEngine = new TestEmulator(target, build, [2, 4, 6]);
        StateCapture Capture(TestNode node, TestEmulator engine)
        {
            var rom = Path.Combine(node.Root, "game.iso");
            File.WriteAllBytes(rom, [1, 2, 3]);
            return new(engine, node.Node.Catalog, node.Node.Files, "game-test", rom, Path.Combine(node.Root, "transfer"));
        }
        var a = Capture(left, aEngine);
        var b = Capture(right, bEngine);
        var saved = await a.SaveAsync();
        await right.Node.SyncWithAsync(left.Node.Catalog.DeviceId);
        Assert.Equal(saved, Assert.Single(await b.AvailableAsync(true)));
        Assert.Empty(await b.AvailableAsync());
        Assert.Null(await b.ResumeLatestAsync());
        await Assert.ThrowsAsync<InvalidDataException>(() => b.LoadAsync(saved));
        await Assert.ThrowsAsync<InvalidDataException>(() => b.LoadAsync(saved with { RomHash = new string('f', 64) }, true));
        Assert.Null(bEngine.Loaded);
        await b.LoadAsync(saved, true);
        Assert.Equal(aEngine.Bytes, bEngine.Loaded);
        var returned = await b.SaveAsync();
        Assert.Equal(saved.Id, returned.ParentId);
        await left.Node.SyncWithAsync(right.Node.Catalog.DeviceId);
        await a.LoadAsync(returned, true);
        Assert.Equal(bEngine.Bytes, aEngine.Loaded);
        Assert.Equal(aEngine.Bytes, right.Node.Catalog.StatePayload(saved.ContentHash));
        Assert.Equal(bEngine.Bytes, left.Node.Catalog.StatePayload(returned.ContentHash));
        Assert.True(PortableStateCandidates.Allows(target, build, saved with { RomHash = new string('b', 64) }));
        Assert.False(PortableStateCandidates.Allows(target, new string('c', 64), saved));
        Assert.False(PortableStateCandidates.Allows(target, build, saved with { CoreBuild = new string('d', 64) }));
        Assert.False(PortableStateCandidates.Allows(EmulatorEngine.Xbox, build, saved));
        Assert.False(PortableStateCandidates.Allows(target, build, saved with { Engine = EmulatorEngine.Xbox }));
    }

    private sealed class TestEmulator(EmulatorEngine kind, string build, byte[] bytes) : IStateEmulator
    {
        public EmulatorEngine Engine => kind;
        public string StateCoreBuild => build;
        public byte[] Bytes => bytes;
        public byte[]? Loaded { get; private set; }
        public bool CanAttemptState(GameStateRecord state) => state.CoreBuild == build
            || PortableStateCandidates.Allows(kind, build, state);
        public Task SaveStateAsync(string path) => File.WriteAllBytesAsync(path, bytes);
        public async Task LoadStateAsync(string path) => Loaded = await File.ReadAllBytesAsync(path);
    }
}

