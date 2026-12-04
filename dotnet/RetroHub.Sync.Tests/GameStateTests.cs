using System.Security.Cryptography;

namespace RetroHub.Sync.Tests;

public sealed class GameStateTests
{
    [Fact]
    public async Task Verified_content_identity_avoids_reading_ROM_again_but_external_files_are_checked()
    {
        await using var node=TestNode.Create();var engine=new FakeEngine();
        string hash=node.Node.Files.Import(new byte[]{1,2,3});
        var cached=new StateCapture(engine,node.Node.Catalog,node.Node.Files,"game-test",
            Path.Combine(node.Root,"not-opened.iso"),Path.Combine(node.Root,"transfer"),hash);
        var saved=await cached.SaveAsync();Assert.Equal(hash,saved.RomHash);
        var external=Path.Combine(node.Root,"external.iso");File.WriteAllBytes(external,[4,5,6]);
        var checkedFile=new StateCapture(engine,node.Node.Catalog,node.Node.Files,"game-test",external,Path.Combine(node.Root,"transfer"));
        Assert.Empty(await checkedFile.AvailableAsync());
    }
    [Fact]
    public void Shortcut_requires_both_buttons_and_a_complete_release()
    {
        var chord = new ControllerMenuChord();
        Assert.False(chord.Update(true, false, true));
        Assert.True(chord.Update(true, true, true));
        Assert.False(chord.Update(true, true, true));
        Assert.False(chord.Update(false, true, true));
        Assert.False(chord.Update(true, true, true));
        Assert.False(chord.Update(false, false, true));
        Assert.True(chord.Update(true, true, true));
        Assert.False(new ControllerMenuChord().Update(true, true, false));
        var heldOutsideGame = new ControllerMenuChord();
        Assert.False(heldOutsideGame.Update(true, true, false));
        Assert.False(heldOutsideGame.Update(true, true, true));
    }

    [Fact]
    public void Menu_chord_accepts_select_first_and_consumes_until_both_release()
    {
        var chord = new ControllerMenuChord();
        Assert.False(chord.Update(false, true, true));
        Assert.False(chord.Consuming);
        Assert.True(chord.Update(true, true, true));
        for (int i = 0; i < 100; i++) Assert.False(chord.Update(true, true, true));
        Assert.True(chord.Consuming);
        Assert.False(chord.Update(true, false, true));
        Assert.True(chord.Consuming);
        Assert.False(chord.Update(false, false, true));
        Assert.False(chord.Consuming);
        Assert.True(chord.Update(true, true, true));
    }

    [Fact]
    public async Task State_bytes_survive_database_reopen_and_restore()
    {
        await using var node = TestNode.Create();
        var engine = new FakeEngine();
        var capture = Capture(node, engine);
        var saved = await capture.SaveAsync();
        Assert.Equal(engine.Bytes, node.Node.Catalog.StatePayload(saved.ContentHash));
        using (var reopened = Catalog.Open(Path.Combine(node.Root, "retrohub.db"), node.Node.Catalog.DeviceId, "test"))
            Assert.Equal(engine.Bytes, reopened.StatePayload(saved.ContentHash));
        await capture.LoadAsync(saved);
        Assert.Equal(engine.Bytes, engine.Loaded);
        Assert.Empty(Directory.GetFiles(Path.Combine(node.Root, "transfer")));
    }

    [Fact]
    public async Task Synced_state_is_stored_in_remote_database_and_can_be_loaded()
    {
        await using var left = TestNode.Create();
        await using var right = TestNode.Create();
        await TestNode.Pair(left, right);
        var sourceEngine = new FakeEngine();
        var source = Capture(left, sourceEngine);
        var saved = await source.SaveAsync();
        await right.Node.SyncWithAsync(left.Node.Catalog.DeviceId);
        var targetEngine = new FakeEngine();
        var target = Capture(right, targetEngine);
        var available = await target.AvailableAsync();
        Assert.Equal(saved, Assert.Single(available));
        Assert.Equal(sourceEngine.Bytes, right.Node.Catalog.StatePayload(saved.ContentHash));
        var receipt = Assert.Single(right.Node.Catalog.Replicas(saved.Id));
        Assert.Equal(left.Node.Catalog.DeviceId, receipt.PeerId);
        // A newer save needs its own acknowledgement; an older successful sync
        // must not make a new local-only state appear up to date.
        var newer = await target.SaveAsync();
        Assert.Empty(right.Node.Catalog.Replicas(newer.Id));
        await target.LoadAsync(available[0]);
        Assert.Equal(sourceEngine.Bytes, targetEngine.Loaded);
        await right.Node.SyncWithAsync(left.Node.Catalog.DeviceId);
        Assert.Equal(2, (await target.AvailableAsync()).Count);
    }

    [Fact]
    public async Task Independent_device_states_are_kept_without_overwriting_each_other()
    {
        await using var left = TestNode.Create();
        await using var right = TestNode.Create();
        await TestNode.Pair(left, right);
        var a = Capture(left, new FakeEngine());
        var b = Capture(right, new FakeEngine { Bytes = [7, 8, 9] });
        var first = await a.SaveAsync();
        var second = await b.SaveAsync();
        await left.Node.SyncWithAsync(right.Node.Catalog.DeviceId);
        Assert.Equal(2, (await a.AvailableAsync()).Count);
        Assert.Equal(2, (await b.AvailableAsync()).Count);
        Assert.NotEqual(first.ContentHash, second.ContentHash);
    }

    [Fact]
    public async Task Failed_native_save_does_not_publish_a_state()
    {
        await using var node = TestNode.Create();
        var capture = Capture(node, new FakeEngine { FailSave = true });
        await Assert.ThrowsAsync<IOException>(() => capture.SaveAsync());
        Assert.Empty(node.Node.Catalog.BuildManifest().States);
    }

    [Fact]
    public async Task Different_game_or_build_is_rejected_before_native_load()
    {
        await using var node = TestNode.Create();
        var engine = new FakeEngine();
        var capture = Capture(node, engine);
        var state = await capture.SaveAsync();
        await Assert.ThrowsAsync<InvalidDataException>(() => capture.LoadAsync(state with { RomHash = new string('b', 64) }));
        await Assert.ThrowsAsync<InvalidDataException>(() => capture.LoadAsync(state with { CoreBuild = new string('c', 64) }));
        Assert.Null(engine.Loaded);
    }

    [Fact]
    public async Task Corrupt_payload_cannot_be_registered_in_database_or_manifest()
    {
        await using var node = TestNode.Create();
        var capture = Capture(node, new FakeEngine());
        var state = await capture.SaveAsync();
        Assert.Throws<InvalidDataException>(() => node.Node.Catalog.StoreState(
            state with { Id = Guid.NewGuid().ToString("N") }, [4, 5, 6], node.Node.Files));
        Assert.Single(node.Node.Catalog.BuildManifest().States);
    }

    [Fact]
    public async Task Play_checkpoints_are_idempotent_and_survive_reopen()
    {
        await using var node = TestNode.Create();
        var catalog = node.Node.Catalog;
        var at = DateTimeOffset.UtcNow;
        catalog.CheckpointPlay("session-a", "game-a", TimeSpan.FromMinutes(10), at);
        catalog.CheckpointPlay("session-a", "game-a", TimeSpan.FromMinutes(10), at);
        catalog.CheckpointPlay("session-a", "game-a", TimeSpan.FromMinutes(5), at.AddMinutes(-5));
        catalog.CheckpointPlay("session-b", "game-a", TimeSpan.FromMinutes(20), at.AddMinutes(20));
        catalog.CheckpointPlay("session-c", "game-b", TimeSpan.FromHours(4), at);
        using var reopened = Catalog.Open(Path.Combine(node.Root, "retrohub.db"), catalog.DeviceId, "test");
        Assert.Equal(TimeSpan.FromMinutes(30), reopened.Activity("game-a").Played);
        Assert.Equal(at.AddMinutes(20), reopened.Activity("game-a").LastPlayed);
        Assert.Equal(TimeSpan.Zero, reopened.Activity("never-played").Played);
        Assert.Null(reopened.Activity("never-played").LastPlayed);
    }

    [Fact]
    public async Task Automatic_resume_selects_newest_compatible_state_and_keeps_its_parent()
    {
        await using var node = TestNode.Create();
        var engine = new FakeEngine();
        var capture = Capture(node, engine);
        var saved = await capture.SaveAsync();
        var newer = saved with { Id = Guid.NewGuid().ToString("N"), CreatedAt = saved.CreatedAt.AddMinutes(1) };
        node.Node.Catalog.StoreState(newer, engine.Bytes, node.Node.Files);
        node.Node.Catalog.StoreState(newer with
        {
            Id = Guid.NewGuid().ToString("N"), CoreBuild = new string('b', 64), CreatedAt = saved.CreatedAt.AddMinutes(2)
        }, engine.Bytes, node.Node.Files);
        Assert.Equal(newer, await capture.ResumeLatestAsync());
        Assert.Equal(engine.Bytes, engine.Loaded);
        Assert.Equal(newer.Id, (await capture.SaveAsync()).ParentId);
    }

    [Fact]
    public async Task Automatic_resume_without_a_state_does_not_call_native_load()
    {
        await using var node = TestNode.Create();
        var engine = new FakeEngine();
        var capture=Capture(node,engine);
        Assert.False(await capture.HasSavedStatesAsync());
        Assert.Null(await capture.ResumeLatestAsync());
        Assert.Null(engine.Loaded);
    }

    [Fact]
    public async Task Existing_incompatible_saves_are_distinguished_from_no_saves()
    {
        await using var node=TestNode.Create();
        await Capture(node,new FakeEngine()).SaveAsync();
        var engine=new FakeEngine {Build=new string('b',64)};
        var capture=Capture(node,engine);
        Assert.True(await capture.HasSavedStatesAsync());
        Assert.Null(await capture.ResumeLatestAsync());
        Assert.Null(engine.Loaded);
    }

    [Fact]
    public async Task Automatic_resume_reports_native_failure_without_trying_an_older_save()
    {
        await using var node = TestNode.Create();
        var source = Capture(node, new FakeEngine());
        var first = await source.SaveAsync();
        var second = first with { Id = Guid.NewGuid().ToString("N"), CreatedAt = first.CreatedAt.AddMinutes(1) };
        node.Node.Catalog.StoreState(second, [1, 5, 9], node.Node.Files);
        var failing = new FakeEngine { FailLoad = true };
        await Assert.ThrowsAsync<IOException>(() => Capture(node, failing).ResumeLatestAsync());
        Assert.Equal(1, failing.LoadCalls);
    }

    [Fact]
    public async Task Repeated_import_reuses_verified_database_bytes_without_rereading_the_file()
    {
        await using var node = TestNode.Create();
        var engine = new FakeEngine();
        var state = await Capture(node, engine).SaveAsync();
        var manifest = node.Node.Catalog.BuildManifest();
        // The database already has verified bytes. A repeat must not touch the
        // backing payload; a genuinely new state still validates it normally.
        node.Node.Files.PlaceUnchecked(state.ContentHash, [0, 0, 0]);
        node.Node.Catalog.ImportStates(manifest, node.Node.Files);
        Assert.Equal(engine.Bytes, node.Node.Catalog.StatePayload(state.ContentHash));
        Assert.Single(node.Node.Catalog.StatesForGame("game-test"));
        manifest.States.Clear();
        manifest.States.Add(state with { Id = Guid.NewGuid().ToString("N") });
        Assert.Throws<InvalidDataException>(() => node.Node.Catalog.ImportStates(manifest, node.Node.Files));
    }

    [Fact]
    public async Task Repeated_import_repairs_missing_blob_and_rejects_changed_metadata()
    {
        await using var node = TestNode.Create();
        var engine = new FakeEngine();
        var state = await Capture(node, engine).SaveAsync();
        var manifest = node.Node.Catalog.BuildManifest();
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + Path.Combine(node.Root, "retrohub.db")))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "DELETE FROM EmulatorStateBlobs";
            command.ExecuteNonQuery();
        }
        node.Node.Catalog.ImportStates(manifest, node.Node.Files);
        Assert.Equal(engine.Bytes, node.Node.Catalog.StatePayload(state.ContentHash));
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + Path.Combine(node.Root, "retrohub.db")))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "UPDATE EmulatorStateBlobs SET Payload = X'00'";
            command.ExecuteNonQuery();
        }
        node.Node.Catalog.ImportStates(manifest, node.Node.Files);
        Assert.Equal(engine.Bytes, node.Node.Catalog.StatePayload(state.ContentHash));
        manifest.States.Clear();
        manifest.States.Add(state with { ParentId = Guid.NewGuid().ToString("N") });
        Assert.Throws<InvalidDataException>(() => node.Node.Catalog.ImportStates(manifest, node.Node.Files));
    }

    private static StateCapture Capture(TestNode node, FakeEngine engine)
    {
        var rom = Path.Combine(node.Root, "game.iso");
        File.WriteAllBytes(rom, [1, 2, 3]);
        return new(engine, node.Node.Catalog, node.Node.Files, "game-test", rom, Path.Combine(node.Root, "transfer"));
    }

    private sealed class FakeEngine : IStateEmulator
    {
        public EmulatorEngine Engine => EmulatorEngine.Dolphin;
        public string Build {get;init;}=new('a',64);
        public string StateCoreBuild => Build;
        public byte[] Bytes { get; init; } = [1, 5, 9];
        public bool FailSave { get; init; }
        public bool FailLoad { get; init; }
        public int LoadCalls { get; private set; }
        public byte[]? Loaded { get; private set; }
        public async Task SaveStateAsync(string path)
        {
            await File.WriteAllBytesAsync(path, Bytes);
            if (FailSave)
                throw new IOException("Native save failed.");
        }
        public async Task LoadStateAsync(string path)
        {
            LoadCalls++;
            if (FailLoad) throw new IOException("Native restore failed.");
            Loaded = await File.ReadAllBytesAsync(path);
        }
    }
}
