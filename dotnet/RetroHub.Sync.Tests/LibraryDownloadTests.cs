namespace RetroHub.Sync.Tests;

public sealed class LibraryDownloadTests
{
    [Fact]
    public async Task Folder_game_is_listed_without_copying_then_downloaded_on_request()
    {
        await using var host = TestNode.Create(autoDownloadGames: false);
        await using var phone = TestNode.Create(autoDownloadGames: false);
        string games = Path.Combine(host.Root, "games"); Directory.CreateDirectory(games);
        byte[] bytes = new byte[190_000]; Random.Shared.NextBytes(bytes);
        File.WriteAllBytes(Path.Combine(games, "Test.iso"), bytes);
        FolderLibrary.Apply(host.Node.Catalog, [new("xbox", games)]);
        LibraryIndex.Publish(host.Node.Catalog);
        var game = Assert.Single(host.Node.Catalog.GameLocations());
        Assert.True(Identifiers.IsSha256(game.RomHash));
        Assert.Equal("Test.iso", host.Node.Catalog.GameFileName(game.Id));
        Assert.Empty(host.Node.Files.Hashes()); // No duplicate ROM copy on host.
        Assert.True(host.Node.Files.Contains(game.RomHash));
        await TestNode.Pair(host, phone);
        await phone.Node.SyncWithAsync(host.Node.Catalog.DeviceId);
        var remote = Assert.Single(phone.Node.Catalog.Library());
        Assert.Equal(game.Id, remote.Id); Assert.False(remote.Local);
        Assert.Equal("Test.iso", phone.Node.Catalog.GameFileName(game.Id));
        Assert.False(phone.Node.Files.Contains(game.RomHash));
        // Saves continue syncing while ROM downloads remain opt-in.
        string save = host.Node.Files.Import(new byte[] {1,2,3});
        host.Node.Catalog.NoteFile(save, 3); host.Node.Catalog.AddSnapshot("save", game.Id, save, host.Node.Catalog.DeviceId, null, DateTimeOffset.UtcNow);
        await phone.Node.SyncWithAsync(host.Node.Catalog.DeviceId);
        Assert.True(phone.Node.Files.Contains(save)); Assert.False(phone.Node.Files.Contains(game.RomHash));
        // Simulate an interrupted download and resume from its stored prefix.
        phone.Node.Files.SeedPartial(game.RomHash, bytes[..70000]);
        await phone.Node.DownloadAsync("127.0.0.1", host.Node.Port, game.RomHash);
        phone.Node.Catalog.MarkGameDownloaded(game.Id);
        Assert.True(Assert.Single(phone.Node.Catalog.Library()).Local);
        using var downloaded = phone.Node.Files.Open(game.RomHash); using var output = new MemoryStream(); downloaded.CopyTo(output);
        Assert.Equal(bytes, output.ToArray());
        string manifest = System.Text.Json.JsonSerializer.Serialize(host.Node.Catalog.BuildManifest(), JsonOptions.Value);
        Assert.DoesNotContain(games.Replace("\\", "\\\\"), manifest);
    }
    [Fact]
    public async Task Provider_game_can_be_served_and_materialized_without_relying_on_a_native_path()
    {
        await using var node = TestNode.Create(autoDownloadGames: false);
        byte[] bytes = [5,6,7,8,9]; string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
        string id = node.Node.Catalog.AddFolderGame("Provider", "ps2", "content://games/document/42", bytes.Length);
        node.Node.Catalog.IndexGameFile(id, new(hash, "content://games/document/42", bytes.Length, 1, "Provider.chd"));
        node.Node.Files.IsProviderFileAvailable = _ => true;
        node.Node.Files.OpenProviderFile = _ => new MemoryStream(bytes);
        Assert.True(node.Node.Files.Contains(hash)); Assert.Empty(node.Node.Files.Hashes());
        Assert.Equal(bytes.Length, node.Node.Files.Length(hash));
        await using var peer = TestNode.Create(autoDownloadGames: false);
        await TestNode.Pair(node, peer);
        await peer.Node.SyncWithAsync(node.Node.Catalog.DeviceId);
        Assert.False(peer.Node.Files.Contains(hash));
        await peer.Node.DownloadAsync("127.0.0.1", node.Node.Port, hash);
        using (var copy = peer.Node.Files.Open(hash))
        {
            using var downloaded = new MemoryStream(); copy.CopyTo(downloaded); Assert.Equal(bytes, downloaded.ToArray());
        }
        byte[] chunk = new byte[3]; node.Node.Files.Read(hash, 1, chunk); Assert.Equal(new byte[] {6,7,8}, chunk);
        string path = node.Node.Files.LinkForPlay(hash, node.Node.Catalog.GameFileName(id)!);
        Assert.EndsWith(".chd", path); Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Contains(hash, node.Node.Files.Hashes());
    }
    [Fact]
    public async Task A_complete_partial_finishes_without_requiring_the_source_online()
    {
        await using var node = TestNode.Create(autoDownloadGames: false);
        byte[] bytes = [1,3,5,7,9];
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
        node.Node.Files.SeedPartial(hash, bytes);
        await node.Node.DownloadAsync("127.0.0.1", 1, hash);
        Assert.True(node.Node.Files.Contains(hash)); Assert.False(File.Exists(node.Node.Files.PartialPath(hash)));
    }
    [Fact]
    public async Task Changed_source_is_not_served_under_an_old_hash()
    {
        await using var host = TestNode.Create(autoDownloadGames: false);
        string path = Path.Combine(host.Root, "game.iso"); File.WriteAllBytes(path, [1,2,3]);
        host.Node.Catalog.AddFolderGame("Game", "xbox", path, 3); LibraryIndex.Publish(host.Node.Catalog);
        string oldHash = Assert.Single(host.Node.Catalog.GameLocations()).RomHash;
        await using var peer = TestNode.Create(autoDownloadGames: false);
        await TestNode.Pair(host, peer); await peer.Node.SyncWithAsync(host.Node.Catalog.DeviceId);
        File.WriteAllBytes(path, [4,5,6,7]);
        Assert.False(host.Node.Files.Contains(oldHash));
        host.Node.Catalog.RefreshGameAvailability(host.Node.Files.Contains);
        Assert.False(Assert.Single(host.Node.Catalog.Library()).Local);
        LibraryIndex.Publish(host.Node.Catalog);
        Assert.NotEqual(oldHash, Assert.Single(host.Node.Catalog.GameLocations()).RomHash);
        Assert.DoesNotContain(oldHash, host.Node.Catalog.BuildManifest().Files);
        string newHash = Assert.Single(host.Node.Catalog.GameLocations()).RomHash;
        // The source initiates against a peer with stale metadata.
        await host.Node.SyncWithAsync(peer.Node.Catalog.DeviceId);
        Assert.Equal(newHash, Assert.Single(host.Node.Catalog.GameLocations()).RomHash);
        Assert.Equal(newHash, Assert.Single(peer.Node.Catalog.GameLocations()).RomHash);
        await peer.Node.DownloadAsync("127.0.0.1", host.Node.Port, newHash);
        using var current = peer.Node.Files.Open(newHash); using var result = new MemoryStream(); current.CopyTo(result);
        Assert.Equal(new byte[] {4,5,6,7}, result.ToArray());
    }
    [Fact]
    public async Task One_roms_folder_assigns_supported_console_subfolders_without_mislabeling_others()
    {
        await using var node = TestNode.Create(autoDownloadGames: false);
        string root = Path.Combine(node.Root, "ROMs");
        foreach (string name in new[] { "ps2", "gamecube", "psp", "3do" })
        {
            Directory.CreateDirectory(Path.Combine(root, name)); File.WriteAllBytes(Path.Combine(root, name, name + ".iso"), [1,2,3]);
        }
        var roots = ConsoleFolders.Expand([new("auto", root)]);
        Assert.Equal(3, roots.Count);
        FolderLibrary.Apply(node.Node.Catalog, roots);
        var games = node.Node.Catalog.GameLocations();
        Assert.Equal(3, games.Count);
        Assert.Equal("ps2", games.Single(g => g.Title == "ps2").SystemName);
        Assert.Equal("gamecube", games.Single(g => g.Title == "gamecube").SystemName);
        Assert.Equal("psp", games.Single(g => g.Title == "psp").SystemName);
        Assert.DoesNotContain(games, g => g.Title == "3do");
    }
}
