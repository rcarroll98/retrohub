namespace RetroHub.Sync.Tests;

public sealed class PeerConnectionTests
{
    [Fact]
    public async Task Failed_or_successful_old_sync_cannot_recreate_a_revoked_peer()
    {
        await using var node=TestNode.Create(); var catalog=node.Node.Catalog;
        catalog.UpsertPeer("phone","192.168.1.2",8740,"paired"); var old=catalog.FindPeer("phone")!;
        catalog.RemovePeer("phone");
        Assert.False(catalog.UpdatePeerConnection(old,"unreachable"));
        Assert.False(catalog.UpdatePeerConnection(old,"reached"));
        Assert.Empty(catalog.ListPeers());
    }
    [Fact]
    public async Task Old_sync_cannot_overwrite_an_internet_repair_or_new_pairing_at_same_address()
    {
        await using var node=TestNode.Create(); var catalog=node.Node.Catalog;
        catalog.UpsertPeer("phone","192.168.1.2",8740,"paired"); var old=catalog.FindPeer("phone")!;
        catalog.UpsertPeer("phone",InternetPeer.Host("phone"),8740,"paired");
        Assert.False(catalog.UpdatePeerConnection(old,"unreachable"));
        Assert.Equal(InternetPeer.Host("phone"),catalog.FindPeer("phone")!.MagicDns);
        var internet=catalog.FindPeer("phone")!;
        catalog.UpsertPeer("phone",internet.MagicDns,internet.Port,"paired");
        Assert.NotEqual(internet.PairingStamp,catalog.FindPeer("phone")!.PairingStamp);
        Assert.False(catalog.UpdatePeerConnection(internet,"unreachable"));
        var current=catalog.FindPeer("phone")!;
        Assert.True(catalog.UpdatePeerConnection(current,"reached"));
        Assert.Equal("reached",catalog.FindPeer("phone")!.ConnectionState);
    }
    [Fact]
    public async Task Status_changes_preserve_local_callback_address_and_pairing_version()
    {
        await using var node=TestNode.Create(); var catalog=node.Node.Catalog;
        catalog.UpsertPeer("phone","192.168.1.2",8740,"paired","192.168.1.3"); var peer=catalog.FindPeer("phone")!;
        Assert.True(catalog.UpdatePeerConnection(peer,"unreachable"));
        var offline=catalog.FindPeer("phone")!;
        Assert.Equal(peer.PairingStamp,offline.PairingStamp); Assert.Equal(peer.LocalHost,offline.LocalHost);
        Assert.True(catalog.UpdatePeerConnection(offline,"reached"));
    }
    [Fact]
    public void Status_distinguishes_pairing_from_connectivity()
    {
        Assert.Equal("No paired devices",PeerConnectionStatus.Summary([]));
        Assert.Equal("1 device paired · offline",PeerConnectionStatus.Summary([new("phone","host",8740,"unreachable")]));
        Assert.Equal("1 device paired · checking connection",PeerConnectionStatus.Summary([new("phone","host",8740,"paired")]));
        Assert.Equal("2 devices paired · 1 connected",PeerConnectionStatus.Summary([new("phone","host",8740,"reached"),new("mac","host2",8740,"unreachable")]));
    }
}
