namespace RetroHub.Sync;

public sealed record GameActivity(TimeSpan Played, DateTimeOffset? LastPlayed);
public sealed record StateReplica(string PeerId, DateTimeOffset ConfirmedAt);

public sealed partial class Catalog
{
    private void MigrateActivity() => Execute("""
        CREATE TABLE IF NOT EXISTS PlaySessions (
          Id TEXT PRIMARY KEY, GameId TEXT NOT NULL, Seconds REAL NOT NULL, LastPlayed TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS StateReplicas (
          StateId TEXT NOT NULL, PeerId TEXT NOT NULL, ConfirmedAt TEXT NOT NULL,
          PRIMARY KEY (StateId, PeerId));
        """);

    // Absolute checkpoints are idempotent and survive an unexpected app exit.
    public void CheckpointPlay(string sessionId, string gameId, TimeSpan elapsed, DateTimeOffset at)
    {
        if (elapsed < TimeSpan.Zero || !double.IsFinite(elapsed.TotalSeconds))
            throw new ArgumentOutOfRangeException(nameof(elapsed));
        lock (_gate)
            Execute("""
                INSERT INTO PlaySessions (Id, GameId, Seconds, LastPlayed) VALUES ($id, $game, $seconds, $at)
                ON CONFLICT(Id) DO UPDATE SET Seconds=MAX(Seconds, excluded.Seconds),
                  LastPlayed=MAX(LastPlayed, excluded.LastPlayed)
                """, ("$id", sessionId), ("$game", gameId), ("$seconds", elapsed.TotalSeconds),
                ("$at", at.ToUniversalTime().ToString("O")));
    }

    public GameActivity Activity(string gameId)
    {
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT COALESCE(SUM(Seconds),0), MAX(LastPlayed) FROM PlaySessions WHERE GameId=$game";
            cmd.Parameters.AddWithValue("$game", gameId);
            using var row = cmd.ExecuteReader();
            row.Read();
            return new(TimeSpan.FromSeconds(row.GetDouble(0)), row.IsDBNull(1) ? null : DateTimeOffset.Parse(row.GetString(1)));
        }
    }

    public IReadOnlyDictionary<string, long> PlaySessionCounts(IReadOnlyDictionary<string, string> canonicalIds)
    {
        lock (_gate)
        {
            using var command = _db.CreateCommand();
            command.CommandText = "SELECT GameId, COUNT(*) FROM PlaySessions WHERE Seconds > 0 GROUP BY GameId";
            using var reader = command.ExecuteReader();
            var counts = new Dictionary<string, long>(StringComparer.Ordinal);
            while (reader.Read())
            {
                var id = reader.GetString(0);
                var canonical = canonicalIds.GetValueOrDefault(id, id);
                counts[canonical] = counts.GetValueOrDefault(canonical) + reader.GetInt64(1);
            }
            return counts;
        }
    }

    public IReadOnlyList<GameStateRecord> StatesForGame(string gameId)
    {
        lock (_gate)
            return ReadStatesLocked().Where(s => s.GameId == gameId).OrderByDescending(s => s.CreatedAt).ToArray();
    }

    // Called only after a successful exchange and a fresh remote manifest.
    public void ConfirmStateReplicas(string peerId, ManifestDocument remote, DateTimeOffset at)
    {
        lock (_gate)
        {
            var localSaves = ReadStatesLocked().Select(s => (s.Id, s.ContentHash))
                .Concat(ReadSnapshotsLocked(null).Select(s => (s.Id, s.ContentHash)));
            var remoteSaves = remote.States.Select(s => (s.Id, s.ContentHash))
                .Concat(remote.Snapshots.Select(s => (s.Id, s.ContentHash))).ToHashSet();
            foreach (var local in localSaves)
                if (remoteSaves.Contains(local))
                    Execute("""
                        INSERT INTO StateReplicas (StateId, PeerId, ConfirmedAt) VALUES ($state, $peer, $at)
                        ON CONFLICT(StateId, PeerId) DO UPDATE SET ConfirmedAt=excluded.ConfirmedAt
                        """, ("$state", local.Id), ("$peer", peerId), ("$at", at.ToUniversalTime().ToString("O")));
        }
    }

    public IReadOnlyList<StateReplica> Replicas(string stateId)
    {
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT PeerId, ConfirmedAt FROM StateReplicas WHERE StateId=$state ORDER BY ConfirmedAt DESC";
            cmd.Parameters.AddWithValue("$state", stateId);
            using var row = cmd.ExecuteReader();
            var list = new List<StateReplica>();
            while (row.Read()) list.Add(new(row.GetString(0), DateTimeOffset.Parse(row.GetString(1))));
            return list;
        }
    }
}
