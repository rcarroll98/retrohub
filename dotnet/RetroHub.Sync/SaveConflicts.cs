namespace RetroHub.Sync;

public sealed partial class Catalog
{
    // Keep both histories, with a new descendant that explicitly selects one
    // payload. A later offline edit still forms a conflict of its own.
    public string ResolveSaveConflict(string gameId, string selectedId)
    {
        lock (_gate)
        {
            var tips = TipsLocked(gameId);
            if (tips.Count < 2 || !tips.Contains(selectedId)) throw new InvalidOperationException("Save choices changed. Sync and choose again.");
            var selected = ReadSnapshotsLocked(gameId).Single(s => s.Id == selectedId);
            string id = Guid.NewGuid().ToString("N");
            using var transaction = _db.BeginTransaction();
            Run(transaction, "INSERT INTO SaveSnapshots (Id, GameId, ContentHash, AuthorDeviceId, CreatedAt) VALUES ($id, $game, $hash, $author, $at)",
                ("$id", id), ("$game", gameId), ("$hash", selected.ContentHash), ("$author", DeviceId), ("$at", DateTimeOffset.UtcNow.ToString("O")));
            foreach (string parent in tips)
                Run(transaction, "INSERT INTO SnapshotParents (SnapshotId, ParentSnapshotId) VALUES ($id, $parent)", ("$id", id), ("$parent", parent));
            transaction.Commit(); return id;
        }
    }
}
