namespace RetroHub.Sync.Tests;

public sealed class LibraryFolderTests
{
    [Fact]
    public void Folder_and_access_token_survive_reopen_and_are_not_shared()
    {
        string root = Directory.CreateTempSubdirectory("retrohub-folders-").FullName;
        try
        {
            string db = Path.Combine(root, "catalog.db");
            using (var catalog = Catalog.Open(db, "device", "test"))
                catalog.SaveLibraryFolder("xboxDirectory", "content://provider/tree/games", "persisted-access");
            using var reopened = Catalog.Open(db, "device", "test");
            var folder = reopened.LibraryFolder("xboxDirectory");
            Assert.Equal("content://provider/tree/games", folder?.Location);
            Assert.Equal("persisted-access", folder?.AccessToken);
            var manifest = System.Text.Json.JsonSerializer.Serialize(reopened.BuildManifest(), JsonOptions.Value);
            Assert.DoesNotContain("content://", manifest); Assert.DoesNotContain("persisted-access", manifest);
            reopened.SaveLibraryFolder("xboxDirectory", "D:/Games/Xbox", null);
            Assert.Equal("D:/Games/Xbox", reopened.LibraryFolder("xboxDirectory")?.Location);
            Assert.Null(reopened.LibraryFolder("xboxDirectory")?.AccessToken);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }
}
