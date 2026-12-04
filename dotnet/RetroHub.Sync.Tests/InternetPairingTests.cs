using System.Net;

namespace RetroHub.Sync.Tests;

public sealed class InternetPairingTests
{
    [Fact]
    public async Task Group_introductions_carry_Tailcat_routes_and_unpair_propagates_over_tunnels()
    {
        await using var a = await InternetNode.Create(); await using var b = await InternetNode.Create(); await using var c = await InternetNode.Create();
        var nodes = new[] { a, b, c };
        foreach (var source in nodes) foreach (var destination in nodes) source.Transport.Destinations[destination.Transport.Address] = destination.Node.Port;
        async Task Pair(InternetNode target, InternetNode caller)
        {
            target.Node.Pairing.Enable(TimeSpan.FromMinutes(1));
            var invite = new InternetPairingInvite(target.Catalog.DeviceId, target.Transport.Address, target.Node.Pairing.Code!, DateTimeOffset.UtcNow.AddMinutes(1));
            var work = caller.Node.PairAsync(InternetPeer.Host(invite.DeviceId), InternetPeer.Port, invite.Code, invite: invite);
            for (int i = 0; i < 300 && !target.Node.Pairing.HasPending; i++) await Task.Delay(10);
            Assert.True(target.Node.Pairing.HasPending); target.Node.Pairing.Accept(); await work;
        }
        await Pair(a, b); await Pair(a, c);
        await a.Node.SyncWithAsync(b.Catalog.DeviceId); await a.Node.SyncWithAsync(c.Catalog.DeviceId);
        Assert.Equal(c.Transport.Address, await b.Transport.PeerAddressAsync(c.Catalog.DeviceId));
        Assert.Equal(b.Transport.Address, await c.Transport.PeerAddressAsync(b.Catalog.DeviceId));
        await b.Node.SyncWithAsync(c.Catalog.DeviceId);
        await a.Node.UnpairDeviceAsync(c.Catalog.DeviceId);
        Assert.Null(b.Catalog.FindPeer(c.Catalog.DeviceId)); Assert.Empty(c.Catalog.ListPeers());
    }
    [Fact]
    public async Task Saved_Tailcat_addresses_recover_stale_LAN_pairing_routes_in_both_directions()
    {
        await using var left=await InternetNode.Create(); await using var right=await InternetNode.Create();
        left.Transport.Destinations[right.Transport.Address]=right.Node.Port;
        right.Transport.Destinations[left.Transport.Address]=left.Node.Port;
        left.Node.Pairing.Enable(TimeSpan.FromMinutes(1));
        var invite=new InternetPairingInvite(left.Catalog.DeviceId,left.Transport.Address,left.Node.Pairing.Code!,DateTimeOffset.UtcNow.AddMinutes(1));
        var pair=right.Node.PairAsync(InternetPeer.Host(invite.DeviceId),InternetPeer.Port,invite.Code,invite:invite);
        for(int i=0;i<500&&!left.Node.Pairing.HasPending;i++) await Task.Delay(10);
        Assert.True(left.Node.Pairing.HasPending); left.Node.Pairing.Accept(); await pair;
        // Simulate the previous bug: a stale sync wrote its old captured LAN route.
        left.Catalog.UpsertPeer(right.Catalog.DeviceId,"192.0.2.10",8740,"unreachable");
        right.Catalog.UpsertPeer(left.Catalog.DeviceId,"192.0.2.11",8740,"unreachable");
        await right.Node.SyncWithAsync(left.Catalog.DeviceId);
        Assert.Equal(InternetPeer.Host(left.Catalog.DeviceId),right.Catalog.FindPeer(left.Catalog.DeviceId)!.MagicDns);
        Assert.Equal(InternetPeer.Host(right.Catalog.DeviceId),left.Catalog.FindPeer(right.Catalog.DeviceId)!.MagicDns);
        Assert.Equal("reached",left.Catalog.FindPeer(right.Catalog.DeviceId)!.ConnectionState);
        Assert.Equal("reached",right.Catalog.FindPeer(left.Catalog.DeviceId)!.ConnectionState);
    }
    [Fact]
    public void Dense_pairing_QR_can_be_scanned_and_preserves_the_exact_invite()
    {
        var now = DateTimeOffset.UtcNow;
        string payload = new InternetPairingInvite(Id, Address, "123456", now.AddMinutes(2)).Encode();
        using var qr = QRCoder.QRCodeGenerator.GenerateQrCode(payload, QRCoder.QRCodeGenerator.ECCLevel.M);
        int size = qr.ModuleMatrix.Count * 4; byte[] pixels = new byte[size * size * 4];
        for (int y=0;y<size;y++) for (int x=0;x<size;x++)
        {
            byte color = qr.ModuleMatrix[y/4][x/4] ? (byte)0 : (byte)255; int p=(y*size+x)*4;
            pixels[p]=color; pixels[p+1]=color; pixels[p+2]=color; pixels[p+3]=255;
        }
        string decoded = RetroHub.App.PairingQr.Decode(pixels,size,size);
        Assert.Equal(payload,decoded);
        Assert.Equal(Address,InternetPairingInvite.Parse(decoded,now).Address);
        Assert.NotEmpty(RetroHub.App.PairingQr.Render(payload));
    }
    static readonly string Id = new('a', 32);
    static readonly string Address = "tc" + new string('B', 100);
    [Fact]
    public void Invite_round_trip_rejects_expired_or_unrelated_payloads()
    {
        var now = DateTimeOffset.UtcNow;
        var invite = new InternetPairingInvite(Id, Address, "123456", now.AddMinutes(2));
        var decoded = InternetPairingInvite.Parse(invite.Encode(), now);
        Assert.Equal(Id, decoded.DeviceId); Assert.Equal(Address, decoded.Address); Assert.Equal("123456", decoded.Code);
        Assert.Throws<FormatException>(() => InternetPairingInvite.Parse(invite.Encode(), now.AddMinutes(3)));
        Assert.Throws<FormatException>(() => InternetPairingInvite.Parse("https://example.com/", now));
        Assert.Throws<FormatException>(() => InternetPairingInvite.Parse(new string('x', 5000), now));
        Assert.Throws<FormatException>(() => InternetPairingInvite.Parse((invite with { Address = "192.168.1.1" }).Encode(), now));
        Assert.Throws<FormatException>(() => InternetPairingInvite.Parse((invite with { DeviceId = "bad" }).Encode(), now));
        Assert.Throws<FormatException>(() => InternetPairingInvite.Parse((invite with { ExpiresAt = now.AddDays(1) }).Encode(), now));
    }

    [Fact]
    public async Task Internet_pairing_and_bidirectional_sync_use_authenticated_tunnels()
    {
        await using var left = await InternetNode.Create(); await using var right = await InternetNode.Create();
        left.Transport.Destinations[right.Transport.Address] = right.Node.Port;
        right.Transport.Destinations[left.Transport.Address] = left.Node.Port;
        left.Node.Pairing.Enable(TimeSpan.FromMinutes(1));
        var invite = new InternetPairingInvite(left.Catalog.DeviceId, left.Transport.Address, left.Node.Pairing.Code!, DateTimeOffset.UtcNow.AddMinutes(1));
        var pairing = right.Node.PairAsync(InternetPeer.Host(invite.DeviceId), InternetPeer.Port, invite.Code, invite: invite);
        for (int i = 0; i < 200 && !left.Node.Pairing.HasPending; i++) await Task.Delay(10);
        Assert.True(left.Node.Pairing.HasPending); Assert.Empty(left.Catalog.ListPeers());
        left.Node.Pairing.Accept(); await pairing;
        Assert.Equal(left.Transport.Address, await right.Transport.PeerAddressAsync(left.Catalog.DeviceId));
        string game = left.Catalog.AddLocalGame("test", "psp", new string('b', 64), 1);
        string Put(InternetNode n, byte[] bytes, string? parent)
        {
            using var m = new MemoryStream(bytes); var hash = n.Files.Import(m); n.Catalog.NoteFile(hash, bytes.Length);
            string id = Guid.NewGuid().ToString("N"); n.Catalog.AddSnapshot(id, game, hash, n.Catalog.DeviceId, parent, DateTimeOffset.UtcNow); return id;
        }
        string first = Put(left, [1,2,3], null);
        await right.Node.SyncWithAsync(left.Catalog.DeviceId);
        Assert.Contains(right.Catalog.Snapshots(game), s => s.Id == first);
        string second = Put(right, [4,5,6], first);
        await left.Node.SyncWithAsync(right.Catalog.DeviceId);
        Assert.Contains(left.Catalog.Snapshots(game), s => s.Id == second);
        Assert.True(left.Transport.Connections > 0 && right.Transport.Connections > 0);
        await left.Node.Credentials.RevokeAsync(right.Catalog.DeviceId);
        await Assert.ThrowsAsync<PeerException>(() => right.Node.SyncWithAsync(left.Catalog.DeviceId));
    }

    sealed class FakeTransport : ITailcatTransport
    {
        public string Address { get; } = "tc" + Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        public Dictionary<string,int> Destinations { get; } = new();
        readonly Dictionary<string,string> peers = new();
        public int Connections;
        public async Task<Stream> ConnectAsync(string address, CancellationToken ct)
        {
            Interlocked.Increment(ref Connections); var tcp = new System.Net.Sockets.TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, Destinations[address], ct); return tcp.GetStream();
        }
        public Task<string?> PeerAddressAsync(string id) => Task.FromResult(peers.GetValueOrDefault(id));
        public Task RememberPeerAsync(string id, string address) { peers[id] = address; return Task.CompletedTask; }
    }
    sealed class InternetNode : IAsyncDisposable
    {
        public required Catalog Catalog; public required FileStore Files; public required PeerNode Node; public required FakeTransport Transport; public required string Root;
        public static Task<InternetNode> Create()
        {
            string root = Directory.CreateTempSubdirectory("retrohub-internet-test-").FullName; var id = Guid.NewGuid().ToString("N");
            var catalog = Catalog.Open(Path.Combine(root,"db"),id,"test"); var files = new FileStore(Path.Combine(root,"files")); var t = new FakeTransport();
            var node = PeerNode.Start(new PeerNodeOptions { Catalog=catalog, Files=files, Credentials=new MemoryCredentialStore(id), MagicDns="127.0.0.1", Candidates=[IPAddress.Loopback], Internet=t, AutoDownloadGames=false });
            return Task.FromResult(new InternetNode { Catalog=catalog,Files=files,Node=node,Transport=t,Root=root });
        }
        public async ValueTask DisposeAsync() { await Node.DisposeAsync(); Catalog.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(Root,true); }
    }
}
