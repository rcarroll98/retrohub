namespace RetroHub.Sync;

public sealed record GameStateRecord(
    string Id, string GameId, string RomHash, EmulatorEngine Engine,
    string CoreBuild, string ContentHash, long Size, string AuthorDeviceId,
    DateTimeOffset CreatedAt, string? ParentId);

public sealed partial class Catalog
{
    public const long MaxStateBytes = 256L * 1024 * 1024;

    private void MigrateStates() => Execute("""
        CREATE TABLE IF NOT EXISTS EmulatorStates (
          Id TEXT PRIMARY KEY, GameId TEXT NOT NULL, RomHash TEXT NOT NULL,
          Engine INTEGER NOT NULL, CoreBuild TEXT NOT NULL, ContentHash TEXT NOT NULL,
          Size INTEGER NOT NULL, AuthorDeviceId TEXT NOT NULL, CreatedAt TEXT NOT NULL,
          ParentId TEXT
        );
        CREATE INDEX IF NOT EXISTS IX_EmulatorStates_Game ON EmulatorStates(RomHash, Engine, CoreBuild);
        CREATE TABLE IF NOT EXISTS EmulatorStateBlobs (Hash TEXT PRIMARY KEY, Payload BLOB NOT NULL);
        """);

    public IReadOnlyList<GameStateRecord> GameStates(string romHash, EmulatorEngine engine, string coreBuild)
    {
        lock (_gate)
            return ReadStatesLocked().Where(s => s.RomHash == romHash && s.Engine == engine && s.CoreBuild == coreBuild)
                .OrderByDescending(s => s.CreatedAt).ThenBy(s => s.Id, StringComparer.Ordinal).ToList();
    }

    public IReadOnlyList<GameStateRecord> GameStates(string romHash, EmulatorEngine engine, bool includeFamily = false)
    {
        lock (_gate)
            return ReadStatesLocked().Where(s => s.RomHash == romHash
                && (includeFamily ? PortableStateCandidates.SameFamily(s.Engine, engine) : s.Engine == engine))
                .OrderByDescending(s => s.CreatedAt).ThenBy(s => s.Id, StringComparer.Ordinal).ToList();
    }

    public byte[] StatePayload(string hash)
    {
        lock (_gate)
        {
            using var command = _db.CreateCommand();
            command.CommandText = "SELECT Payload FROM EmulatorStateBlobs WHERE Hash = $hash";
            command.Parameters.AddWithValue("$hash", hash);
            return command.ExecuteScalar() as byte[] ?? throw new FileNotFoundException("The state has not synced to this device yet.");
        }
    }

    // The content store serves peer transfers; SQLite also holds the actual
    // state bytes. Publish the manifest row only after the verified bytes exist.
    public void StoreState(GameStateRecord state, byte[] payload, FileStore files)
    {
        ValidateState(state, payload);
        var hash = files.Import(payload);
        lock (_gate)
        {
            using var transaction = _db.BeginTransaction();
            using (var command = _db.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO EmulatorStateBlobs (Hash, Payload) VALUES ($hash, $payload)
                    ON CONFLICT(Hash) DO UPDATE SET Payload = excluded.Payload
                    WHERE length(EmulatorStateBlobs.Payload) <> length(excluded.Payload)
                    """;
                command.Parameters.AddWithValue("$hash", hash);
                command.Parameters.AddWithValue("$payload", payload);
                command.ExecuteNonQuery();
            }
            Run(transaction, """
                INSERT OR IGNORE INTO EmulatorStates
                (Id, GameId, RomHash, Engine, CoreBuild, ContentHash, Size, AuthorDeviceId, CreatedAt, ParentId)
                VALUES ($id, $game, $rom, $engine, $build, $hash, $size, $author, $created, $parent)
                """, ("$id", state.Id), ("$game", state.GameId), ("$rom", state.RomHash),
                ("$engine", (int)state.Engine), ("$build", state.CoreBuild), ("$hash", hash),
                ("$size", state.Size), ("$author", state.AuthorDeviceId),
                ("$created", state.CreatedAt.ToUniversalTime().ToString("O")), ("$parent", (object?)state.ParentId ?? DBNull.Value));
            transaction.Commit();
            NoteFileLocked(hash, state.Size);
        }
    }

    public void ImportStates(ManifestDocument manifest, FileStore files)
    {
        Dictionary<string, GameStateRecord> stored;
        lock (_gate) stored = ReadStatesLocked().ToDictionary(s => s.Id, StringComparer.Ordinal);
        foreach (var state in manifest.States)
        {
            if (state.Size <= 0 || state.Size > MaxStateBytes || !files.Contains(state.ContentHash))
                continue;
            if (files.Length(state.ContentHash) != state.Size)
                throw new InvalidDataException("The synced state size does not match its metadata.");
            if (stored.TryGetValue(state.Id, out var previous))
            {
                if (previous != state)
                    throw new InvalidDataException("A synced state ID has conflicting metadata.");
                // States are immutable and were verified on first import. Do
                // not allocate, hash and reinsert every multi-MB payload on
                // every peer exchange. Still repair a missing/truncated blob.
                lock (_gate)
                {
                    using var command = _db.CreateCommand();
                    command.CommandText = "SELECT length(Payload) FROM EmulatorStateBlobs WHERE Hash = $hash";
                    command.Parameters.AddWithValue("$hash", state.ContentHash);
                    if (command.ExecuteScalar() is long size && size == state.Size)
                        continue;
                }
            }
            using var input = files.Open(state.ContentHash);
            var bytes = new byte[checked((int)state.Size)];
            input.ReadExactly(bytes);
            StoreState(state, bytes, files);
            stored[state.Id] = state;
        }
    }

    private static void ValidateState(GameStateRecord state, byte[] payload)
    {
        if (!Identifiers.IsId(state.Id) || !Identifiers.IsId(state.GameId) || !Identifiers.IsId(state.AuthorDeviceId)
            || !Identifiers.IsSha256(state.RomHash) || !Identifiers.IsSha256(state.ContentHash)
            || !Identifiers.IsSha256(state.CoreBuild) || !Enum.IsDefined(state.Engine)
            || state.ParentId is not null && !Identifiers.IsId(state.ParentId)
            || payload.LongLength <= 0 || payload.LongLength > MaxStateBytes || payload.LongLength != state.Size
            || Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant() != state.ContentHash)
            throw new InvalidDataException("The emulator state or its content hash is invalid.");
    }

    private List<GameStateRecord> ReadStatesLocked()
    {
        using var command = _db.CreateCommand();
        command.CommandText = "SELECT Id, GameId, RomHash, Engine, CoreBuild, ContentHash, Size, AuthorDeviceId, CreatedAt, ParentId FROM EmulatorStates ORDER BY CreatedAt, Id";
        using var reader = command.ExecuteReader();
        var list = new List<GameStateRecord>();
        while (reader.Read())
            list.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2), (EmulatorEngine)reader.GetInt32(3),
                reader.GetString(4), reader.GetString(5), reader.GetInt64(6), reader.GetString(7),
                DateTimeOffset.Parse(reader.GetString(8), System.Globalization.CultureInfo.InvariantCulture),
                reader.IsDBNull(9) ? null : reader.GetString(9)));
        return list;
    }
}

// Trigger once per chord, then require BOTH buttons to be released before rearming.
public sealed class ControllerMenuChord
{
    private bool _latched;
    public bool Update(bool start, bool select, bool playing)
        => UpdateChord(start && select, start || select, playing);

    public bool UpdateChord(bool together, bool anyHeld, bool playing)
    {
        if (!anyHeld)
            _latched = false;
        if (!together || _latched)
            return false;
        _latched = true;
        return playing;
    }
    public bool Consuming => _latched;
}
