namespace RetroHub.Sync;

public sealed partial class Catalog
{
    public DateTimeOffset? LastPeerSync(string id)
    {
        lock (_gate)
        {
            using var command = _db.CreateCommand();
            command.CommandText = "SELECT LastExchangeAt FROM SyncState WHERE PeerDeviceId=$id";
            command.Parameters.AddWithValue("$id", id);
            return DateTimeOffset.TryParse(command.ExecuteScalar() as string, out var at) ? at : null;
        }
    }
    void EnsureDeviceKeys() => Execute("CREATE TABLE IF NOT EXISTS DeviceKeys (DeviceId TEXT PRIMARY KEY, PublicKey TEXT NOT NULL)");
    public string? DevicePublicKey(string id)
    {
        lock (_gate)
        {
            EnsureDeviceKeys(); using var command = _db.CreateCommand();
            command.CommandText = "SELECT PublicKey FROM DeviceKeys WHERE DeviceId=$id";
            command.Parameters.AddWithValue("$id", id); return command.ExecuteScalar() as string;
        }
    }
    public void SaveDevicePublicKey(string id, string publicKey)
    {
        if (!Identifiers.IsId(id) || !DeviceIdentity.ValidPublicKey(publicKey)) throw new IOException("Invalid device public key.");
        lock (_gate)
        {
            EnsureDeviceKeys();
            Execute("INSERT INTO DeviceKeys (DeviceId,PublicKey) VALUES ($id,$key) ON CONFLICT(DeviceId) DO UPDATE SET PublicKey=excluded.PublicKey",
                ("$id", id), ("$key", publicKey));
        }
    }
    public string DeviceName(string id)
    {
        lock (_gate)
        {
            using var command = _db.CreateCommand();
            command.CommandText = "SELECT Name FROM Devices WHERE Id=$id";
            command.Parameters.AddWithValue("$id", id);
            return command.ExecuteScalar() as string ?? "Device " + id[..Math.Min(8, id.Length)];
        }
    }
    public void SaveDeviceName(string id, string name)
    {
        if (!Identifiers.IsId(id) || string.IsNullOrWhiteSpace(name)) return;
        name = new string(name.Where(c => !char.IsControl(c)).Take(128).ToArray());
        lock (_gate) Execute("INSERT INTO Devices (Id,Name,CreatedAt) VALUES ($id,$name,$at) ON CONFLICT(Id) DO UPDATE SET Name=excluded.Name",
            ("$id", id), ("$name", name), ("$at", DateTimeOffset.UtcNow.ToString("O")));
    }
}
