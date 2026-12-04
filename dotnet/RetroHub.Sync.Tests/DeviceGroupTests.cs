using System.Text;

namespace RetroHub.Sync.Tests;

public sealed class DeviceGroupTests
{
    static async Task Join(TestNode a, TestNode b, TestNode c)
    {
        await TestNode.Pair(a, b); await TestNode.Pair(a, c);
        await a.Node.SyncWithAsync(b.Node.Catalog.DeviceId);
        await a.Node.SyncWithAsync(c.Node.Catalog.DeviceId);
    }

    [Fact]
    public async Task Pair_once_introduces_other_devices_and_saves_sync_directly_without_sharing_private_credentials()
    {
        await using var a = TestNode.Create(autoDownloadGames: false);
        await using var b = TestNode.Create(autoDownloadGames: false);
        await using var c = TestNode.Create(autoDownloadGames: false);
        await Join(a, b, c);
        Assert.NotNull(b.Node.Catalog.FindPeer(c.Node.Catalog.DeviceId));
        Assert.NotNull(c.Node.Catalog.FindPeer(b.Node.Catalog.DeviceId));
        Assert.True(b.Node.Credentials.TryGetPeer(c.Node.Catalog.DeviceId, out string introduced));
        Assert.StartsWith("identity:", introduced);
        Assert.NotEqual(c.Node.Credentials.LocalCredential, introduced);
        string hash = b.Node.Files.Import(new byte[] { 4, 8, 15, 16 }); b.Node.Catalog.NoteFile(hash, 4);
        string game = b.Node.Catalog.AddLocalGame("Test game", "ps2", new string('a', 64), 1);
        b.Node.Catalog.AddSnapshot("save1", game, hash, b.Node.Catalog.DeviceId, null, DateTimeOffset.UtcNow);
        await c.Node.SyncWithAsync(b.Node.Catalog.DeviceId);
        Assert.True(c.Node.Files.Contains(hash));
        Assert.Equal("test", c.Node.Catalog.DeviceName(b.Node.Catalog.DeviceId));
    }

    [Fact]
    public async Task Unpair_removes_the_device_from_reachable_members_and_explicit_pairing_can_rejoin()
    {
        await using var a = TestNode.Create(); await using var b = TestNode.Create(); await using var c = TestNode.Create();
        await Join(a, b, c);
        string removed = c.Node.Catalog.DeviceId;
        await a.Node.UnpairDeviceAsync(removed);
        Assert.Null(a.Node.Catalog.FindPeer(removed)); Assert.Null(b.Node.Catalog.FindPeer(removed));
        Assert.Empty(c.Node.Catalog.ListPeers());
        Assert.False(b.Node.Credentials.TryGetPeer(removed, out _));
        Assert.True(b.Node.Catalog.GroupRemoved(removed));
        await a.Node.SyncWithAsync(b.Node.Catalog.DeviceId);
        Assert.Null(a.Node.Catalog.FindPeer(removed));
        await TestNode.Pair(a, c);
        await a.Node.SyncWithAsync(c.Node.Catalog.DeviceId);
        await a.Node.SyncWithAsync(b.Node.Catalog.DeviceId);
        Assert.False(b.Node.Catalog.GroupRemoved(removed));
        Assert.NotNull(b.Node.Catalog.FindPeer(removed));
        await b.Node.SyncWithAsync(removed);
    }

    [Fact]
    public async Task Offline_member_gets_persistent_removal_and_stale_membership_cannot_resurrect_it()
    {
        await using var a = TestNode.Create(); await using var b = TestNode.Create(); await using var c = TestNode.Create();
        await Join(a, b, c);
        string removed = c.Node.Catalog.DeviceId;
        var stale = b.Node.Catalog.GroupMembers().Single(m => m.DeviceId == removed);
        await b.Node.StopListeningAsync(); await c.Node.StopListeningAsync();
        await a.Node.UnpairDeviceAsync(removed);
        // The offline device initiates against the surviving member after return.
        b.Node.StartListening();
        a.Node.Catalog.UpdatePeerConnection(a.Node.Catalog.FindPeer(b.Node.Catalog.DeviceId)!, "paired", port: b.Node.Port);
        await b.Node.SyncWithAsync(a.Node.Catalog.DeviceId);
        Assert.True(b.Node.Catalog.GroupRemoved(removed)); Assert.Null(b.Node.Catalog.FindPeer(removed));
        Assert.False(b.Node.Catalog.ApplyGroupMembership(stale));
    }

    [Fact]
    public async Task Existing_legacy_pairing_upgrades_without_requiring_another_code()
    {
        await using var a = TestNode.Create(); await using var b = TestNode.Create();
        await a.Node.Credentials.RememberPeerAsync(b.Node.Catalog.DeviceId, b.Node.Credentials.LocalCredential);
        await b.Node.Credentials.RememberPeerAsync(a.Node.Catalog.DeviceId, a.Node.Credentials.LocalCredential);
        a.Node.Catalog.UpsertPeer(b.Node.Catalog.DeviceId, "127.0.0.1", b.Node.Port, "paired");
        b.Node.Catalog.UpsertPeer(a.Node.Catalog.DeviceId, "127.0.0.1", a.Node.Port, "paired");
        await a.Node.SyncWithAsync(b.Node.Catalog.DeviceId);
        Assert.Equal(DeviceIdentity.PublicKey(b.Node.Credentials.LocalSigningKey), a.Node.Catalog.DevicePublicKey(b.Node.Catalog.DeviceId));
        Assert.Equal(DeviceIdentity.PublicKey(a.Node.Credentials.LocalSigningKey), b.Node.Catalog.DevicePublicKey(a.Node.Catalog.DeviceId));
    }

    [Fact]
    public async Task Knowing_a_legacy_shared_credential_cannot_impersonate_an_upgraded_device()
    {
        await using var a = TestNode.Create(); await using var b = TestNode.Create();
        await TestNode.Pair(a, b);
        var headers = RequestSigning.Headers(b.Node.Catalog.DeviceId, b.Node.Credentials.LocalCredential, "GET", "/v1/manifest", [], null, DateTimeOffset.UtcNow);
        var response = await HttpExchange.SendAsync("127.0.0.1", a.Node.Port, "GET", "/v1/manifest", [], headers, CancellationToken.None);
        Assert.Equal(401, response.Status);
        var unsigned = await HttpExchange.SendAsync("127.0.0.1", a.Node.Port, "GET", "/v1/device-group", [], null, CancellationToken.None);
        Assert.Equal(401, unsigned.Status);
    }

    [Fact]
    public void Roster_encryption_is_bound_to_the_recipient_and_rejects_tampering()
    {
        string a = DeviceIdentity.Create(), b = DeviceIdentity.Create(), c = DeviceIdentity.Create();
        byte[] data = Encoding.UTF8.GetBytes("private network roster");
        byte[] sealedData = DeviceGroupEncryption.Seal(data, "a", a, "b", DeviceIdentity.PublicKey(b));
        Assert.Equal(data, DeviceGroupEncryption.Open(sealedData, "a", DeviceIdentity.PublicKey(a), "b", b));
        Assert.Throws<IOException>(() => DeviceGroupEncryption.Open(sealedData, "a", DeviceIdentity.PublicKey(a), "b", c));
        sealedData[^1] ^= 1;
        Assert.Throws<IOException>(() => DeviceGroupEncryption.Open(sealedData, "a", DeviceIdentity.PublicKey(a), "b", b));
    }

    [Fact]
    public async Task Simultaneous_sync_does_not_deadlock_device_group_exchange()
    {
        await using var a = TestNode.Create(); await using var b = TestNode.Create();
        await TestNode.Pair(a, b);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await Task.WhenAll(a.Node.SyncWithAsync(b.Node.Catalog.DeviceId, timeout.Token), b.Node.SyncWithAsync(a.Node.Catalog.DeviceId, timeout.Token));
    }
}
