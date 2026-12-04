namespace RetroHub.Sync;

public sealed record LibraryFolder(string Key, string Location, string? AccessToken, DateTimeOffset UpdatedAt);

public sealed partial class Catalog
{
    private void EnsureLibraryFolders() => Execute("""
        CREATE TABLE IF NOT EXISTS LibraryFolders (
          FolderKey TEXT PRIMARY KEY, Location TEXT NOT NULL,
          AccessToken TEXT NULL, UpdatedAt TEXT NOT NULL);
        """);

    // Local device settings: paths and security bookmarks never enter manifests.
    public void SaveLibraryFolder(string key, string location, string? accessToken)
    {
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(location))
            throw new ArgumentException("A folder key and location are required.");
        lock (_gate)
        {
            EnsureLibraryFolders();
            Execute("""
                INSERT INTO LibraryFolders (FolderKey, Location, AccessToken, UpdatedAt)
                VALUES ($key, $path, $token, $at)
                ON CONFLICT(FolderKey) DO UPDATE SET Location=excluded.Location,
                  AccessToken=excluded.AccessToken, UpdatedAt=excluded.UpdatedAt
                """, ("$key", key), ("$path", location), ("$token", (object?)accessToken ?? DBNull.Value),
                ("$at", DateTimeOffset.UtcNow.ToString("O")));
        }
    }
    public LibraryFolder? LibraryFolder(string key)
    {
        lock (_gate)
        {
            EnsureLibraryFolders();
            using var command = _db.CreateCommand();
            command.CommandText = "SELECT Location, AccessToken, UpdatedAt FROM LibraryFolders WHERE FolderKey=$key";
            command.Parameters.AddWithValue("$key", key);
            using var reader = command.ExecuteReader();
            return reader.Read() ? new LibraryFolder(key, reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), DateTimeOffset.Parse(reader.GetString(2))) : null;
        }
    }
}
