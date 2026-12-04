namespace RetroHub.Sync;

public sealed record IndexedGameFile(string Hash, string Path, long Length, long ModifiedTicks, string? FileName = null);

public sealed partial class Catalog
{
    void EnsureGameFileIndex() => Execute("""
        CREATE TABLE IF NOT EXISTS GameFileIndex (
          Hash TEXT PRIMARY KEY, Path TEXT NOT NULL, Length INTEGER NOT NULL, ModifiedTicks INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS GameFileNames (GameId TEXT PRIMARY KEY, FileName TEXT NOT NULL);
        """);
    public void SetGameFileName(string gameId, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(['/', '\\', '\0']) >= 0 || name is "." or "..") return;
        lock (_gate)
        {
            EnsureGameFileIndex();
            Execute("INSERT INTO GameFileNames (GameId, FileName) VALUES ($id, $name) ON CONFLICT(GameId) DO UPDATE SET FileName=excluded.FileName", ("$id", gameId), ("$name", name));
        }
    }
    public string? GameFileName(string gameId)
    {
        lock (_gate)
        {
            EnsureGameFileIndex(); using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT FileName FROM GameFileNames WHERE GameId=$id"; cmd.Parameters.AddWithValue("$id", gameId);
            return cmd.ExecuteScalar() as string;
        }
    }
    public IndexedGameFile? IndexedFile(string hash)
    {
        lock (_gate)
        {
            EnsureGameFileIndex(); using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT Path, Length, ModifiedTicks FROM GameFileIndex WHERE Hash=$hash";
            cmd.Parameters.AddWithValue("$hash", hash); using var r = cmd.ExecuteReader();
            return r.Read() ? new(hash, r.GetString(0), r.GetInt64(1), r.GetInt64(2)) : null;
        }
    }
    public void IndexGameFile(string gameId, IndexedGameFile source)
    {
        if (!Identifiers.IsSha256(source.Hash)) throw new ArgumentException("Invalid game hash.");
        lock (_gate)
        {
            EnsureGameFileIndex();
            string? previous = GameFileHash(gameId);
            Execute("""
                INSERT INTO GameFileIndex (Hash, Path, Length, ModifiedTicks) VALUES ($hash, $path, $size, $time)
                ON CONFLICT(Hash) DO UPDATE SET Path=excluded.Path, Length=excluded.Length, ModifiedTicks=excluded.ModifiedTicks
                """, ("$hash", source.Hash), ("$path", source.Path), ("$size", source.Length), ("$time", source.ModifiedTicks));
            Execute("UPDATE Games SET RomHash=$hash, Size=$size, SourcePath=$path, Local=1, HolderDeviceId=$device WHERE Id=$id",
                ("$id", gameId), ("$hash", source.Hash), ("$size", source.Length), ("$path", source.Path), ("$device", DeviceId));
            NoteFileLocked(source.Hash, source.Length);
            SetGameFileName(gameId, source.FileName ?? Path.GetFileName(source.Path));
            if (previous is not null && previous != source.Hash)
                Execute("""
                    DELETE FROM Files WHERE Hash=$hash
                    AND NOT EXISTS(SELECT 1 FROM Games WHERE RomHash=$hash)
                    AND NOT EXISTS(SELECT 1 FROM SaveSnapshots WHERE ContentHash=$hash)
                    AND NOT EXISTS(SELECT 1 FROM EmulatorStates WHERE ContentHash=$hash)
                    """, ("$hash", previous));
        }
    }
    public void MarkGameDownloaded(string gameId)
    {
        lock (_gate) Execute("UPDATE Games SET Local=1, HolderDeviceId=$device WHERE Id=$id", ("$id", gameId), ("$device", DeviceId));
    }
    public void RefreshGameAvailability(Func<string, bool> available)
    {
        foreach (var game in GameLocations().Where(g => Identifiers.IsSha256(g.RomHash)))
        {
            bool present = available(game.RomHash);
            lock (_gate) Execute("UPDATE Games SET Local=$local WHERE Id=$id", ("$id", game.Id), ("$local", present ? 1 : 0));
        }
    }
}

public static class LibraryIndex
{
    public static void Publish(Catalog catalog, CancellationToken ct = default)
    {
        foreach (var game in catalog.GameLocations())
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(game.SourcePath) || !File.Exists(game.SourcePath)) continue;
            var info = new FileInfo(game.SourcePath);
            var cached = catalog.IndexedFile(game.RomHash);
            if (cached is not null && cached.Path == info.FullName && cached.Length == info.Length && cached.ModifiedTicks == info.LastWriteTimeUtc.Ticks) continue;
            using var stream = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan);
            long size = info.Length, modified = info.LastWriteTimeUtc.Ticks;
            string hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            info.Refresh();
            if (info.Length != size || info.LastWriteTimeUtc.Ticks != modified) throw new IOException("A game changed while indexing. Scan again.");
            catalog.IndexGameFile(game.Id, new(hash, info.FullName, size, modified));
        }
    }
}
