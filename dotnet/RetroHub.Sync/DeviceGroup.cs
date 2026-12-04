namespace RetroHub.Sync;

public sealed class GroupMember
{
    public string DeviceId { get; set; } = "";
    public string Name { get; set; } = "";
    public long Revision { get; set; }
    public string AuthorId { get; set; } = "";
    public bool Removed { get; set; }
    public string Host { get; set; } = "";
    public int Port { get; set; }
    public string? TailcatAddress { get; set; }
    public string PublicKey { get; set; } = "";
}
public sealed class DeviceGroupDocument
{
    public string DeviceId { get; set; } = "";
    public List<GroupMember> Members { get; set; } = [];
}

// Only public identities are introduced. Each device retains its private key.
// The roster is encrypted to an already paired device using ECDH and AES-GCM.
public static class DeviceGroupEncryption
{
    public static byte[] Seal(byte[] plaintext, string sender, string senderKey, string recipient, string recipientKey)
    {
        byte[] key = DeviceIdentity.SharedKey(senderKey, recipientKey), result = new byte[28 + plaintext.Length];
        RandomNumberGenerator.Fill(result.AsSpan(0, 12));
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Encrypt(result.AsSpan(0, 12), plaintext, result.AsSpan(28), result.AsSpan(12, 16), Encoding.UTF8.GetBytes(sender + "->" + recipient));
            return result;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
    public static byte[] Open(byte[] ciphertext, string sender, string senderKey, string recipient, string recipientKey)
    {
        if (ciphertext.Length is < 28 or > 512 * 1024) throw new IOException("Invalid device group message size.");
        byte[] key = DeviceIdentity.SharedKey(recipientKey, senderKey), plaintext = new byte[ciphertext.Length - 28];
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(ciphertext.AsSpan(0, 12), ciphertext.AsSpan(28), ciphertext.AsSpan(12, 16), plaintext, Encoding.UTF8.GetBytes(sender + "->" + recipient));
            return plaintext;
        }
        catch (CryptographicException ex) { throw new IOException("Device group authentication failed.", ex); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}

public sealed partial class Catalog
{
    void EnsureDeviceGroup() => Execute("""
        CREATE TABLE IF NOT EXISTS DeviceGroup (
          DeviceId TEXT PRIMARY KEY, Revision INTEGER NOT NULL, AuthorId TEXT NOT NULL, Removed INTEGER NOT NULL);
        """);
    public IReadOnlyList<GroupMember> GroupMembers()
    {
        lock (_gate)
        {
            EnsureDeviceGroup();
            using var command = _db.CreateCommand();
            command.CommandText = "SELECT DeviceId,Revision,AuthorId,Removed FROM DeviceGroup ORDER BY DeviceId";
            using var reader = command.ExecuteReader(); var result = new List<GroupMember>();
            while (reader.Read()) result.Add(new() { DeviceId = reader.GetString(0), Revision = reader.GetInt64(1), AuthorId = reader.GetString(2), Removed = reader.GetInt64(3) != 0 });
            return result;
        }
    }
    public bool GroupRemoved(string id) => GroupMembers().Any(m => m.DeviceId == id && m.Removed);
    public void InitializeGroupMembers()
    {
        lock (_gate)
        {
            EnsureDeviceGroup();
            foreach (string id in ListPeers().Select(p => p.DeviceId).Append(DeviceId))
                Execute("INSERT OR IGNORE INTO DeviceGroup (DeviceId,Revision,AuthorId,Removed) VALUES ($id,1,$author,0)", ("$id", id), ("$author", DeviceId));
        }
    }
    public void SetGroupMembership(string id, bool removed)
    {
        lock (_gate)
        {
            EnsureDeviceGroup();
            long next = GroupMembers().Select(m => m.Revision).DefaultIfEmpty(0).Max() + 1;
            ApplyGroupMembership(new() { DeviceId = id, Revision = next, AuthorId = DeviceId, Removed = removed });
        }
    }
    public bool ApplyGroupMembership(GroupMember member)
    {
        lock (_gate)
        {
            EnsureDeviceGroup();
            var old = GroupMembers().FirstOrDefault(m => m.DeviceId == member.DeviceId);
            if (old is not null && (old.Revision > member.Revision || old.Revision == member.Revision
                && (string.CompareOrdinal(old.AuthorId, member.AuthorId) > 0 || old.AuthorId == member.AuthorId && (old.Removed || !member.Removed)))) return false;
            Execute("INSERT INTO DeviceGroup (DeviceId,Revision,AuthorId,Removed) VALUES ($id,$rev,$author,$removed) ON CONFLICT(DeviceId) DO UPDATE SET Revision=excluded.Revision,AuthorId=excluded.AuthorId,Removed=excluded.Removed",
                ("$id", member.DeviceId), ("$rev", member.Revision), ("$author", member.AuthorId), ("$removed", member.Removed ? 1 : 0));
            return true;
        }
    }
    internal void DropGroupPeer(string id)
    {
        lock (_gate) Execute("DELETE FROM Peers WHERE DeviceId=$id", ("$id", id));
    }
}

public sealed partial class PeerNode
{
    readonly SemaphoreSlim _groupGate = new(1, 1);
    internal void ExplicitGroupPair(string id)
    {
        Catalog.InitializeGroupMembers();
        if (Catalog.GroupRemoved(Credentials.LocalDeviceId)) Catalog.SetGroupMembership(Credentials.LocalDeviceId, false);
        Catalog.SetGroupMembership(id, false);
    }

    async Task<DeviceGroupDocument> BuildGroupAsync()
    {
        Catalog.InitializeGroupMembers();
        var group = new DeviceGroupDocument { DeviceId = Credentials.LocalDeviceId };
        foreach (var member in Catalog.GroupMembers())
        {
            member.Name = Catalog.DeviceName(member.DeviceId);
            if (member.Removed) { group.Members.Add(member); continue; }
            bool self = member.DeviceId == Credentials.LocalDeviceId;
            var peer = self ? null : Catalog.FindPeer(member.DeviceId);
            if (!self && (peer is null || !Credentials.TryGetPeer(member.DeviceId, out _) || !DeviceIdentity.ValidPublicKey(Catalog.DevicePublicKey(member.DeviceId)))) continue;
            member.Host = self ? MagicDns : peer!.MagicDns; member.Port = self ? Port : peer!.Port;
            member.PublicKey = self ? DeviceIdentity.PublicKey(Credentials.LocalSigningKey) : Catalog.DevicePublicKey(member.DeviceId)!;
            member.TailcatAddress = self ? Internet?.Address : Internet is null ? null : await Internet.PeerAddressAsync(member.DeviceId);
            if (InternetPeer.IsAddress(member.TailcatAddress)) { member.Host = InternetPeer.Host(member.DeviceId); member.Port = InternetPeer.Port; }
            group.Members.Add(member);
        }
        return group;
    }

    static bool ValidMember(GroupMember m) => Identifiers.IsId(m.DeviceId) && Identifiers.IsId(m.AuthorId)
        && m.Revision is > 0 and < long.MaxValue / 2 && m.Name is { Length: <= 128 }
        && (m.Removed || Identifiers.IsDnsName(m.Host) && m.Port is > 0 and <= 65535 && DeviceIdentity.ValidPublicKey(m.PublicKey)
            && (m.TailcatAddress is null or "" || InternetPeer.IsAddress(m.TailcatAddress))
            && (!InternetPeer.IsHost(m.Host) || m.Host == InternetPeer.Host(m.DeviceId) && InternetPeer.IsAddress(m.TailcatAddress)));

    async Task ImportGroupAsync(DeviceGroupDocument group, string sender, CancellationToken ct)
    {
        if (group.DeviceId != sender || group.Members is null || group.Members.Count > 256 || group.Members.Any(m => m is null || !ValidMember(m)))
            throw new IOException("Invalid device group roster.");
        foreach (var member in group.Members.OrderByDescending(m => m.Removed))
        {
            ct.ThrowIfCancellationRequested();
            bool changed = Catalog.ApplyGroupMembership(member);
            var current = Catalog.GroupMembers().First(m => m.DeviceId == member.DeviceId);
            if (current.Removed)
            {
                if (member.DeviceId != Credentials.LocalDeviceId)
                { await Credentials.RevokeAsync(member.DeviceId, ct); Catalog.DropGroupPeer(member.DeviceId); }
                continue;
            }
            if (member.DeviceId == Credentials.LocalDeviceId || member.Removed || Catalog.GroupRemoved(Credentials.LocalDeviceId)) continue;
            bool missing = Catalog.FindPeer(member.DeviceId) is null;
            if (Catalog.DevicePublicKey(member.DeviceId) == member.PublicKey) Catalog.SaveDeviceName(member.DeviceId, member.Name);
            if (!changed && !missing) continue;
            // Do not replace a newer membership with stale credentials/addresses.
            if (current.Revision != member.Revision || current.AuthorId != member.AuthorId) continue;
            string? known = Catalog.DevicePublicKey(member.DeviceId);
            if (known is not null && known != member.PublicKey) throw new IOException("A device identity changed. Pair it again to approve its new identity.");
            if (missing || known is null)
            {
                Catalog.SaveDevicePublicKey(member.DeviceId, member.PublicKey);
                await Credentials.RememberPeerAsync(member.DeviceId, "identity:" + member.PublicKey, ct);
                Catalog.UpsertPeer(member.DeviceId, member.Host, member.Port, "paired");
            }
            if (Internet is not null && InternetPeer.IsAddress(member.TailcatAddress)) await Internet.RememberPeerAsync(member.DeviceId, member.TailcatAddress!);
            Catalog.SaveDeviceName(member.DeviceId, member.Name);
        }
        if (Catalog.GroupRemoved(Credentials.LocalDeviceId))
            foreach (var peer in Catalog.ListPeers()) { await Credentials.RevokeAsync(peer.DeviceId, ct); Catalog.DropGroupPeer(peer.DeviceId); }
    }

    async Task ExchangeGroupAsync(PeerRecord peer, CancellationToken ct)
    {
        if (!DeviceIdentity.ValidPublicKey(Catalog.DevicePublicKey(peer.DeviceId))) return;
        var response = await SendSignedAsync(peer.MagicDns, peer.Port, "GET", "/v1/device-group", [], null, ct);
        if (response.Status == 404) return; // Older builds retain their explicit pairings.
        if (response.Status != 200) throw new PeerException(response.Status, "Device group is unavailable.");
        byte[] encrypted;
        await _groupGate.WaitAsync(ct);
        try
        {
            EnsurePairingCurrent(peer);
            string publicKey = Catalog.DevicePublicKey(peer.DeviceId) ?? throw new IOException("Device was unpaired.");
            var plaintext = DeviceGroupEncryption.Open(response.Body, peer.DeviceId, publicKey, Credentials.LocalDeviceId, Credentials.LocalSigningKey);
            var group = JsonSerializer.Deserialize(plaintext, RetroJsonContext.Default.DeviceGroupDocument) ?? throw new IOException("Empty device group.");
            await ImportGroupAsync(group, peer.DeviceId, ct);
            EnsurePairingCurrent(peer);
            byte[] outgoing = JsonSerializer.SerializeToUtf8Bytes(await BuildGroupAsync(), JsonOptions.Value);
            encrypted = DeviceGroupEncryption.Seal(outgoing, Credentials.LocalDeviceId, Credentials.LocalSigningKey, peer.DeviceId, publicKey);
        }
        finally { _groupGate.Release(); }
        var sent = await SendSignedAsync(peer.MagicDns, peer.Port, "POST", "/v1/device-group", encrypted, null, ct);
        if (sent.Status != 200) throw new PeerException(sent.Status, "Device group update was not accepted.");
    }

    // Existing explicit pairings can pin the upgrade without another code. The
    // old shared credential authenticates the public-key binding exactly once.
    async Task UpgradePeerIdentityAsync(PeerRecord peer, CancellationToken ct)
    {
        if (Catalog.DevicePublicKey(peer.DeviceId) is not null) return;
        if (!Credentials.TryGetPeer(peer.DeviceId, out var secret)) throw new IOException("Device was unpaired.");
        byte[] offered = JsonSerializer.SerializeToUtf8Bytes(new DeviceIdentityResponse
        { DeviceId = Credentials.LocalDeviceId, PublicKey = DeviceIdentity.PublicKey(Credentials.LocalSigningKey) }, JsonOptions.Value);
        var response = await SendSignedAsync(peer.MagicDns, peer.Port, "POST", "/v1/identity", offered, null, ct);
        if (response.Status == 404) return;
        if (response.Status != 200) throw new PeerException(response.Status, "Device identity is unavailable.");
        var identity = JsonSerializer.Deserialize(response.Body, RetroJsonContext.Default.DeviceIdentityResponse);
        if (identity is null || identity.DeviceId != peer.DeviceId || !DeviceIdentity.ValidPublicKey(identity.PublicKey)) throw new IOException("Invalid device identity.");
        string expected = RequestSigning.Sign(secret, identity.DeviceId + "\n" + identity.PublicKey);
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(identity.Proof)))
            throw new IOException("Device identity authentication failed.");
        await _groupGate.WaitAsync(ct);
        try
        {
            EnsurePairingCurrent(peer);
            if (Catalog.DevicePublicKey(peer.DeviceId) is null) Catalog.SaveDevicePublicKey(peer.DeviceId, identity.PublicKey);
        }
        finally { _groupGate.Release(); }
    }

    async Task<OutgoingResponse> HandleGroupAsync(IncomingRequest request, CancellationToken ct)
    {
        string caller = request.Header(RequestSigning.DeviceHeader)!;
        await _groupGate.WaitAsync(ct);
        try
        {
            string? publicKey = Catalog.DevicePublicKey(caller);
            if (Catalog.FindPeer(caller) is null || publicKey is null || Catalog.GroupRemoved(caller))
                return OutgoingResponse.Text(401, "Unauthorized", "Device was unpaired.");
            if (request.Method == "GET")
            {
                var plaintext = JsonSerializer.SerializeToUtf8Bytes(await BuildGroupAsync(), JsonOptions.Value);
                return new OutgoingResponse { ContentType = "application/octet-stream", Body = DeviceGroupEncryption.Seal(plaintext,
                    Credentials.LocalDeviceId, Credentials.LocalSigningKey, caller, publicKey) };
            }
            var decoded = DeviceGroupEncryption.Open(request.Body, caller, publicKey, Credentials.LocalDeviceId, Credentials.LocalSigningKey);
            var group = JsonSerializer.Deserialize(decoded, RetroJsonContext.Default.DeviceGroupDocument) ?? throw new IOException("Empty device group.");
            await ImportGroupAsync(group, caller, ct);
            return OutgoingResponse.Text(200, "OK", "Updated");
        }
        finally { _groupGate.Release(); }
    }

    public async Task UnpairDeviceAsync(string id, CancellationToken ct = default)
    {
        if (id == Credentials.LocalDeviceId || Catalog.FindPeer(id) is null) throw new IOException("Choose a paired device.");
        await _groupGate.WaitAsync(ct);
        List<PeerRecord> recipients;
        try { Catalog.InitializeGroupMembers(); recipients = Catalog.ListPeers().OrderByDescending(p => p.DeviceId == id).ToList(); Catalog.SetGroupMembership(id, true); }
        finally { _groupGate.Release(); }
        // Notify reachable devices now. The persistent removal is also carried in
        // later roster exchanges, so offline members cannot resurrect the device.
        try
        {
            foreach (var peer in recipients)
            {
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(4));
                    string? publicKey = Catalog.DevicePublicKey(peer.DeviceId); if (publicKey is null) continue;
                    byte[] payload = JsonSerializer.SerializeToUtf8Bytes(await BuildGroupAsync(), JsonOptions.Value);
                    await SendSignedAsync(peer.MagicDns, peer.Port, "POST", "/v1/device-group",
                        DeviceGroupEncryption.Seal(payload, Credentials.LocalDeviceId, Credentials.LocalSigningKey, peer.DeviceId, publicKey), null, timeout.Token);
                }
                catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or PeerException) { }
            }
        }
        finally { await Credentials.RevokeAsync(id, CancellationToken.None); Catalog.DropGroupPeer(id); }
    }
}
