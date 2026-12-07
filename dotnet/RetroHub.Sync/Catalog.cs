namespace RetroHub.Sync;

public sealed record LibraryEntry(string Id, string Title, string SystemName, bool Local, string Availability, bool Conflict);

public sealed record GameLocation(string Id, string Title, string SystemName, string RomHash, long Size, string? SourcePath);

public sealed record PeerRecord(string DeviceId, string MagicDns, int Port, string ConnectionState, string? LocalHost = null, string? PairingStamp = null);

public sealed partial class Catalog : IDisposable
{
    private static int _sqliteReady;
    private readonly SqliteConnection _db;
    private readonly object _gate = new();

    public string DeviceId { get; }

    private Catalog(SqliteConnection db, string deviceId)
    {
        _db = db;
        DeviceId = deviceId;
    }

    public static Catalog Open(string path, string deviceId, string deviceName)
    {
        EnsureSqlite();
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false,
            Mode = SqliteOpenMode.ReadWriteCreate
        }.ToString());
        db.Open();
        var catalog = new Catalog(db, deviceId);
        catalog.Migrate();
        catalog.UpsertDevice(deviceName);
        return catalog;
    }

    public string AddLocalGame(string title, string systemName, string sha256, long size)
    {
        var id = Guid.NewGuid().ToString("N");
        lock (_gate)
        {
            Execute(
                """
                INSERT INTO Games (Id, Title, SystemName, RomHash, Size, Local, HolderDeviceId)
                VALUES ($id, $title, $system, $hash, $size, 1, $holder)
                """,
                ("$id", id),
                ("$title", title),
                ("$system", systemName),
                ("$hash", sha256),
                ("$size", size),
                ("$holder", DeviceId));
            NoteFileLocked(sha256, size);
        }
        return id;
    }

    public string AddFolderGame(string title, string systemName, string sourcePath, long size)
    {
        var id = Guid.NewGuid().ToString("N");
        lock (_gate)
        {
            Execute(
                """
                INSERT INTO Games (Id, Title, SystemName, RomHash, Size, Local, HolderDeviceId, SourcePath)
                VALUES ($id, $title, $system, $hash, $size, 1, $holder, $path)
                """,
                ("$id", id),
                ("$title", title),
                ("$system", systemName),
                ("$hash", "folder-" + id),
                ("$size", size),
                ("$holder", DeviceId),
                ("$path", sourcePath));
        }
        return id;
    }

    public void SetSystemAndSource(string id, string systemName, string sourcePath)
    {
        lock (_gate)
        {
            Execute(
                "UPDATE Games SET SystemName = $system, SourcePath = $path WHERE Id = $id",
                ("$system", systemName),
                ("$path", sourcePath),
                ("$id", id));
        }
    }

    public string? SourcePath(string gameId)
    {
        lock (_gate)
        {
            using var command = _db.CreateCommand();
            command.CommandText = "SELECT SourcePath FROM Games WHERE Id = $id";
            command.Parameters.AddWithValue("$id", gameId);
            using var reader = command.ExecuteReader();
            if (!reader.Read() || reader.IsDBNull(0))
                return null;
            return reader.GetString(0);
        }
    }

    public IReadOnlyList<GameLocation> GameLocations()
    {
        lock (_gate)
        {
            using var command = _db.CreateCommand();
            command.CommandText = "SELECT Id, Title, SystemName, RomHash, Size, SourcePath FROM Games";
            using var reader = command.ExecuteReader();
            var list = new List<GameLocation>();
            while (reader.Read())
            {
                list.Add(new GameLocation(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetInt64(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5)));
            }
            return list;
        }
    }

    public void NoteFile(string hash, long size)
    {
        lock (_gate) NoteFileLocked(hash, size);
    }

    public string? GameFileHash(string gameId)
    {
        lock (_gate)
        {
            using var command = _db.CreateCommand();
            command.CommandText = "SELECT RomHash FROM Games WHERE Id = $id";
            command.Parameters.AddWithValue("$id", gameId);
            return command.ExecuteScalar() as string;
        }
    }

    public void AddSnapshot(string id, string gameId, string contentHash, string authorDeviceId, string? parentId, DateTimeOffset createdAt)
    {
        lock (_gate)
        {
            Execute(
                """
                INSERT OR IGNORE INTO SaveSnapshots (Id, GameId, ContentHash, AuthorDeviceId, CreatedAt)
                VALUES ($id, $game, $hash, $author, $created)
                """,
                ("$id", id),
                ("$game", gameId),
                ("$hash", contentHash),
                ("$author", authorDeviceId),
                ("$created", createdAt.ToUniversalTime().ToString("O")));
            if (!string.IsNullOrEmpty(parentId))
            {
                Execute(
                    """
                    INSERT OR IGNORE INTO SnapshotParents (SnapshotId, ParentSnapshotId)
                    VALUES ($id, $parent)
                    """,
                    ("$id", id),
                    ("$parent", parentId));
            }
        }
    }

    public void UpsertPeer(string deviceId, string magicDns, int port, string state, string? localHost = null)
    {
        lock (_gate)
        {
            Execute(
                """
                INSERT INTO Peers (DeviceId, MagicDns, Port, ConnectionState, PairedAt, LocalHost, PairingVersion)
                VALUES ($id, $dns, $port, $state, $at, $local, $version)
                ON CONFLICT(DeviceId) DO UPDATE SET
                  MagicDns = excluded.MagicDns,
                  Port = excluded.Port,
                  ConnectionState = excluded.ConnectionState,
                  PairedAt = excluded.PairedAt,
                  PairingVersion = excluded.PairingVersion,
                  LocalHost = COALESCE(excluded.LocalHost, Peers.LocalHost)
                """,
                ("$id", deviceId),
                ("$dns", magicDns),
                ("$port", port),
                ("$state", state),
                ("$local", (object?)localHost ?? DBNull.Value),
                ("$version", Guid.NewGuid().ToString("N")),
                ("$at", DateTimeOffset.UtcNow.ToString("O")));
        }
    }

    public void RemovePeer(string deviceId)
    {
        lock (_gate) Execute("DELETE FROM Peers WHERE DeviceId = $id", ("$id", deviceId));
    }

    // A sync result may be older than a re-pair or revocation. Never insert a
    // peer or restore a captured endpoint when reporting connection status.
    public bool UpdatePeerConnection(PeerRecord expected, string state, string? host = null, int? port = null)
    {
        lock (_gate)
        {
            using var command = _db.CreateCommand();
            command.CommandText = """
                UPDATE Peers SET ConnectionState=$state, MagicDns=$newhost, Port=$newport
                WHERE DeviceId=$id AND MagicDns=$host AND Port=$port AND PairingVersion=$stamp
                """;
            command.Parameters.AddWithValue("$state", state);
            command.Parameters.AddWithValue("$newhost", host ?? expected.MagicDns);
            command.Parameters.AddWithValue("$newport", port ?? expected.Port);
            command.Parameters.AddWithValue("$id", expected.DeviceId);
            command.Parameters.AddWithValue("$host", expected.MagicDns);
            command.Parameters.AddWithValue("$port", expected.Port);
            command.Parameters.AddWithValue("$stamp", (object?)expected.PairingStamp ?? DBNull.Value);
            return command.ExecuteNonQuery() == 1;
        }
    }

    // Drops this game's library row and save snapshots. A folder path is remembered so a later scan skips that file. The file stays on disk.
    public bool RemoveGame(string gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId))
            return false;
        lock (_gate)
        {
            string? source = null;
            var exists = false;
            using (var command = _db.CreateCommand())
            {
                command.CommandText = "SELECT SourcePath FROM Games WHERE Id = $id";
                command.Parameters.AddWithValue("$id", gameId);
                using var reader = command.ExecuteReader();
                if (reader.Read())
                {
                    exists = true;
                    source = reader.IsDBNull(0) ? null : reader.GetString(0);
                }
            }
            if (!exists)
                return false;

            using var transaction = _db.BeginTransaction();
            Run(transaction, """
                DELETE FROM SnapshotParents
                WHERE SnapshotId IN (SELECT Id FROM SaveSnapshots WHERE GameId = $id)
                """, ("$id", gameId));
            Run(transaction, "DELETE FROM SaveSnapshots WHERE GameId = $id", ("$id", gameId));
            Run(transaction, "DELETE FROM Games WHERE Id = $id", ("$id", gameId));
            if (!string.IsNullOrWhiteSpace(source))
            {
                Run(
                    transaction,
                    "INSERT OR IGNORE INTO RemovedSources (SourcePath) VALUES ($path)",
                    ("$path", Canonical(source)));
            }
            transaction.Commit();
            return true;
        }
    }

    public IReadOnlyList<string> RemovedSources()
    {
        lock (_gate)
        {
            using var command = _db.CreateCommand();
            command.CommandText = "SELECT SourcePath FROM RemovedSources ORDER BY SourcePath";
            using var reader = command.ExecuteReader();
            var list = new List<string>();
            while (reader.Read())
                list.Add(reader.GetString(0));
            return list;
        }
    }

    public void ForgetRemovedSources(IReadOnlyList<string> sourcePaths)
    {
        if (sourcePaths.Count == 0)
            return;
        lock (_gate)
        {
            foreach (var path in sourcePaths)
            {
                if (string.IsNullOrWhiteSpace(path))
                    continue;
                Execute("DELETE FROM RemovedSources WHERE SourcePath = $path", ("$path", path));
            }
        }
    }

    public PeerRecord? FindPeer(string deviceId)
    {
        lock (_gate)
        {
            using var command = _db.CreateCommand();
            command.CommandText = "SELECT DeviceId, MagicDns, Port, ConnectionState, LocalHost, PairingVersion FROM Peers WHERE DeviceId = $id";
            command.Parameters.AddWithValue("$id", deviceId);
            using var reader = command.ExecuteReader();
            if (!reader.Read()) return null;
            return new PeerRecord(reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetString(5));
        }
    }

    public IReadOnlyList<PeerRecord> ListPeers()
    {
        lock (_gate)
        {
            using var command = _db.CreateCommand();
            command.CommandText = "SELECT DeviceId, MagicDns, Port, ConnectionState, LocalHost, PairingVersion FROM Peers ORDER BY MagicDns";
            using var reader = command.ExecuteReader();
            var list = new List<PeerRecord>();
            while (reader.Read())
                list.Add(new PeerRecord(reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetString(5)));
            return list;
        }
    }

    public IReadOnlyList<LibraryEntry> Library()
    {
        lock (_gate)
        {
            EnsureDisplayNames();
            var games = new List<(string Id, string Title, string System, bool Local, string Holder)>();
            using (var command = _db.CreateCommand())
            {
                command.CommandText = "SELECT g.Id,COALESCE(n.DisplayTitle,g.Title),g.SystemName,g.Local,g.HolderDeviceId FROM Games g LEFT JOIN GameDisplayNames n ON n.GameId=g.Id AND n.OriginalTitle=g.Title ORDER BY COALESCE(n.DisplayTitle,g.Title)";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                    games.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3) == 1, reader.GetString(4)));
            }
            return games.Select(game =>
            {
                var availability = game.Local ? "Available locally" : game.Holder == DeviceId ? "Source folder unavailable" : HolderName(game.Holder);
                return new LibraryEntry(game.Id, game.Title, game.System, game.Local, availability, ConflictsLocked(game.Id).Count > 0);
            }).ToList();
        }
    }

    public ManifestDocument BuildManifest()
    {
        lock (_gate)
        {
            var manifest = new ManifestDocument { DeviceId = DeviceId,AvailableGameHashes=[] };
            using(var available=_db.CreateCommand())
            {
                available.CommandText="SELECT DISTINCT RomHash FROM Games WHERE Local=1";
                using var rows=available.ExecuteReader();
                while(rows.Read())if(Identifiers.IsSha256(rows.GetString(0)))manifest.AvailableGameHashes.Add(rows.GetString(0));
            }
            using (var command = _db.CreateCommand())
            {
                command.CommandText = "SELECT Id, Title, SystemName, RomHash, Size FROM Games ORDER BY Title";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    var hash = reader.GetString(3);
                    if (!Identifiers.IsSha256(hash))
                        continue;
                    manifest.Games.Add(new ManifestGame
                    {
                        Id = reader.GetString(0),
                        Title = reader.GetString(1),
                        System = reader.GetString(2),
                        Sha256 = hash,
                        Size = reader.GetInt64(4)
                    });
                }
            }
            using (var command = _db.CreateCommand())
            {
                command.CommandText = "SELECT Hash FROM Files ORDER BY Hash";
                using var reader = command.ExecuteReader();
                while (reader.Read()) manifest.Files.Add(reader.GetString(0));
            }
            manifest.Snapshots.AddRange(ReadSnapshotsLocked(null));
            foreach (var game in manifest.Games) game.FileName = GameFileName(game.Id) ?? "";
            manifest.States.AddRange(ReadStatesLocked());
            manifest.Bios.AddRange(BiosPackages());
            return manifest;
        }
    }

    public IReadOnlyList<ManifestSnapshot> Snapshots(string gameId)
    {
        lock (_gate) return ReadSnapshotsLocked(gameId);
    }

    public void ApplyRemote(ManifestDocument manifest, Func<string, bool> hasFile)
    {
        lock (_gate)
        {
            RecordGameDevices(manifest);
            foreach (var game in manifest.Games)
            {
                // A peer's cached catalog must not revert the source device's
                // newly indexed file. Download-only entries follow the source.
                var source = GameLocations().FirstOrDefault(g => g.Id == game.Id);
                if (source is not null && !string.IsNullOrEmpty(source.SourcePath) && source.RomHash != game.Sha256)
                    continue;
                var local = hasFile(game.Sha256);
                Execute(
                    """
                    INSERT INTO Games (Id, Title, SystemName, RomHash, Size, Local, HolderDeviceId)
                    VALUES ($id, $title, $system, $hash, $size, $local, $holder)
                    ON CONFLICT(Id) DO UPDATE SET
                      RomHash = excluded.RomHash,
                      Local = excluded.Local,
                      Size = excluded.Size,
                      HolderDeviceId = excluded.HolderDeviceId
                    """,
                    ("$id", game.Id),
                    ("$title", game.Title),
                    ("$system", game.System),
                    ("$hash", game.Sha256),
                    ("$size", game.Size),
                    ("$local", local ? 1 : 0),
                    ("$holder", local ? DeviceId : manifest.DeviceId));
                if (local) NoteFileLocked(game.Sha256, game.Size);
                if (!string.IsNullOrEmpty(game.FileName)) SetGameFileName(game.Id, game.FileName);
            }
            foreach (var snapshot in manifest.Snapshots)
            {
                Execute(
                    """
                    INSERT OR IGNORE INTO SaveSnapshots (Id, GameId, ContentHash, AuthorDeviceId, CreatedAt)
                    VALUES ($id, $game, $hash, $author, $created)
                    """,
                    ("$id", snapshot.Id),
                    ("$game", snapshot.GameId),
                    ("$hash", snapshot.ContentHash),
                    ("$author", snapshot.AuthorDeviceId),
                    ("$created", snapshot.CreatedAt));
                foreach (var parent in snapshot.ParentIds)
                {
                    Execute(
                        """
                        INSERT OR IGNORE INTO SnapshotParents (SnapshotId, ParentSnapshotId)
                        VALUES ($id, $parent)
                        """,
                        ("$id", snapshot.Id),
                        ("$parent", parent));
                }
            }
        }
    }

    public void SetSyncState(string peerDeviceId, DateTimeOffset at, string knownVersion)
    {
        lock (_gate)
        {
            Execute(
                """
                INSERT INTO SyncState (PeerDeviceId, LastExchangeAt, KnownVersion)
                VALUES ($id, $at, $version)
                ON CONFLICT(PeerDeviceId) DO UPDATE SET
                  LastExchangeAt = excluded.LastExchangeAt,
                  KnownVersion = excluded.KnownVersion
                """,
                ("$id", peerDeviceId),
                ("$at", at.ToUniversalTime().ToString("O")),
                ("$version", knownVersion));
        }
    }

    public string? SyncVersion(string peerDeviceId)
    {
        lock (_gate)
        {
            using var command = _db.CreateCommand();
            command.CommandText = "SELECT KnownVersion FROM SyncState WHERE PeerDeviceId = $id";
            command.Parameters.AddWithValue("$id", peerDeviceId);
            return command.ExecuteScalar() as string;
        }
    }

    public string? SingleTip(string gameId, bool includeMatchingGames = false)
    {
        lock (_gate)
        {
            var tips = TipsLocked(gameId, includeMatchingGames);
            return tips.Count == 1 ? tips[0] : null;
        }
    }

    public IReadOnlyList<(string Left, string Right, string? Ancestor)> Conflicts(string gameId, bool includeMatchingGames = false)
    {
        lock (_gate) return ConflictsLocked(gameId, includeMatchingGames);
    }

    public IReadOnlyDictionary<string, IReadOnlyList<string>> ParentMap()
    {
        lock (_gate)
        {
            var map = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            using var command = _db.CreateCommand();
            command.CommandText = "SELECT SnapshotId, ParentSnapshotId FROM SnapshotParents";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var id = reader.GetString(0);
                if (!map.TryGetValue(id, out var parents))
                {
                    parents = [];
                    map[id] = parents;
                }
                parents.Add(reader.GetString(1));
            }
            return map.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<string>)pair.Value, StringComparer.Ordinal);
        }
    }

    public void Dispose() => _db.Dispose();

    private void Migrate()
    {
        Execute(
            """
            CREATE TABLE IF NOT EXISTS Devices (
              Id TEXT PRIMARY KEY,
              Name TEXT NOT NULL,
              CreatedAt TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS Peers (
              DeviceId TEXT PRIMARY KEY,
              MagicDns TEXT NOT NULL,
              Port INTEGER NOT NULL,
              ConnectionState TEXT NOT NULL,
              PairedAt TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS Games (
              Id TEXT PRIMARY KEY,
              Title TEXT NOT NULL,
              SystemName TEXT NOT NULL,
              RomHash TEXT NOT NULL,
              Size INTEGER NOT NULL,
              Local INTEGER NOT NULL,
              HolderDeviceId TEXT NOT NULL,
              SourcePath TEXT
            );
            CREATE TABLE IF NOT EXISTS Files (
              Hash TEXT PRIMARY KEY,
              Size INTEGER NOT NULL,
              RelativePath TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS SaveSnapshots (
              Id TEXT PRIMARY KEY,
              GameId TEXT NOT NULL,
              ContentHash TEXT NOT NULL,
              AuthorDeviceId TEXT NOT NULL,
              CreatedAt TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS SnapshotParents (
              SnapshotId TEXT NOT NULL,
              ParentSnapshotId TEXT NOT NULL,
              PRIMARY KEY (SnapshotId, ParentSnapshotId)
            );
            CREATE TABLE IF NOT EXISTS SyncState (
              PeerDeviceId TEXT PRIMARY KEY,
              LastExchangeAt TEXT,
              KnownVersion TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS RemovedSources (
              SourcePath TEXT PRIMARY KEY
            );
            """);
        EnsureSourcePath();
        using (var columns = _db.CreateCommand())
        {
            columns.CommandText = "SELECT COUNT(*) FROM pragma_table_info('Peers') WHERE name = 'LocalHost'";
            if (Convert.ToInt64(columns.ExecuteScalar()) == 0) Execute("ALTER TABLE Peers ADD COLUMN LocalHost TEXT");
        }
        using (var columns = _db.CreateCommand())
        {
            columns.CommandText = "SELECT COUNT(*) FROM pragma_table_info('Peers') WHERE name = 'PairingVersion'";
            if (Convert.ToInt64(columns.ExecuteScalar()) == 0) Execute("ALTER TABLE Peers ADD COLUMN PairingVersion TEXT");
        }
        Execute("UPDATE Peers SET PairingVersion = lower(hex(randomblob(16))) WHERE PairingVersion IS NULL");
        MigrateStates();
        MigrateActivity();
    }

    private void EnsureSourcePath()
    {
        var exists = false;
        using (var command = _db.CreateCommand())
        {
            command.CommandText = "PRAGMA table_info(Games)";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (string.Equals(reader.GetString(1), "SourcePath", StringComparison.OrdinalIgnoreCase))
                    exists = true;
            }
        }
        if (!exists)
            Execute("ALTER TABLE Games ADD COLUMN SourcePath TEXT");
    }

    private void UpsertDevice(string name)
    {
        Execute(
            """
            INSERT INTO Devices (Id, Name, CreatedAt)
            VALUES ($id, $name, $at)
            ON CONFLICT(Id) DO UPDATE SET Name = excluded.Name
            """,
            ("$id", DeviceId),
            ("$name", name),
            ("$at", DateTimeOffset.UtcNow.ToString("O")));
    }

    private void NoteFileLocked(string hash, long size)
    {
        Execute(
            """
            INSERT INTO Files (Hash, Size, RelativePath)
            VALUES ($hash, $size, $path)
            ON CONFLICT(Hash) DO UPDATE SET Size = excluded.Size
            """,
            ("$hash", hash),
            ("$size", size),
            ("$path", hash));
        Execute("UPDATE Games SET Local = 1, HolderDeviceId = $holder WHERE RomHash = $hash", ("$holder", DeviceId), ("$hash", hash));
    }

    private string HolderName(string holder)
    {
        if (holder == DeviceId) return "Available locally";
        using var command = _db.CreateCommand();
        command.CommandText = "SELECT MagicDns FROM Peers WHERE DeviceId = $id";
        command.Parameters.AddWithValue("$id", holder);
        var dns = command.ExecuteScalar() as string;
        return string.IsNullOrEmpty(dns) ? "On another device" : "On " + dns;
    }

    private List<ManifestSnapshot> ReadSnapshotsLocked(string? gameId)
    {
        var snapshots = new List<ManifestSnapshot>();
        using (var command = _db.CreateCommand())
        {
            command.CommandText = gameId is null
                ? "SELECT Id, GameId, ContentHash, AuthorDeviceId, CreatedAt FROM SaveSnapshots ORDER BY CreatedAt"
                : "SELECT Id, GameId, ContentHash, AuthorDeviceId, CreatedAt FROM SaveSnapshots WHERE GameId = $game ORDER BY CreatedAt";
            if (gameId is not null) command.Parameters.AddWithValue("$game", gameId);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                snapshots.Add(new ManifestSnapshot
                {
                    Id = reader.GetString(0),
                    GameId = reader.GetString(1),
                    ContentHash = reader.GetString(2),
                    AuthorDeviceId = reader.GetString(3),
                    CreatedAt = reader.GetString(4)
                });
            }
        }
        var parents = ParentMapLocked();
        foreach (var snapshot in snapshots)
        {
            if (parents.TryGetValue(snapshot.Id, out var list))
                snapshot.ParentIds.AddRange(list);
        }
        return snapshots;
    }

    private Dictionary<string, List<string>> ParentMapLocked()
    {
        var map = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        using var command = _db.CreateCommand();
        command.CommandText = "SELECT SnapshotId, ParentSnapshotId FROM SnapshotParents";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var id = reader.GetString(0);
            if (!map.TryGetValue(id, out var parents))
            {
                parents = [];
                map[id] = parents;
            }
            parents.Add(reader.GetString(1));
        }
        return map;
    }

    private List<string> TipsLocked(string gameId, bool includeMatchingGames = false)
    {
        if (includeMatchingGames)
        {
            var snapshots = UnifiedSnapshots(gameId);
            var parentsInGroup = snapshots.SelectMany(s => s.ParentIds).ToHashSet(StringComparer.Ordinal);
            return snapshots.Where(s => !parentsInGroup.Contains(s.Id)).Select(s => s.Id).ToList();
        }
        var ids = new List<string>();
        using (var command = _db.CreateCommand())
        {
            command.CommandText = "SELECT Id FROM SaveSnapshots WHERE GameId = $game";
            command.Parameters.AddWithValue("$game", gameId);
            using var reader = command.ExecuteReader();
            while (reader.Read()) ids.Add(reader.GetString(0));
        }
        var parents = ParentMapLocked();
        var usedAsParent = new HashSet<string>(parents.Values.SelectMany(list => list), StringComparer.Ordinal);
        return ids.Where(id => !usedAsParent.Contains(id)).ToList();
    }

    private List<(string Left, string Right, string? Ancestor)> ConflictsLocked(string gameId, bool includeMatchingGames = false)
    {
        var tips = TipsLocked(gameId, includeMatchingGames);
        var parents = ParentMapLocked().ToDictionary(pair => pair.Key, pair => (IReadOnlyList<string>)pair.Value, StringComparer.Ordinal);
        var conflicts = new List<(string, string, string?)>();
        for (var i = 0; i < tips.Count; i++)
        {
            for (var j = i + 1; j < tips.Count; j++)
            {
                if (!Ancestry.Branched(tips[i], tips[j], parents)) continue;
                conflicts.Add((tips[i], tips[j], Ancestry.CommonAncestor(tips[i], tips[j], parents)));
            }
        }
        return conflicts;
    }

    private void Execute(string sql, params (string Name, object Value)[] parameters) =>
        Run(null, sql, parameters);

    private void Run(SqliteTransaction? transaction, string sql, params (string Name, object Value)[] parameters)
    {
        using var command = _db.CreateCommand();
        if (transaction is not null)
            command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        command.ExecuteNonQuery();
    }

    private static string Canonical(string path)
    {
        try
        {
            return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
        {
            return path;
        }
    }

    private static void EnsureSqlite()
    {
        if (Interlocked.Exchange(ref _sqliteReady, 1) == 1) return;
        SQLitePCL.Batteries_V2.Init();
    }
}
