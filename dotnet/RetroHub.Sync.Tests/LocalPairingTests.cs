using System.Net;
using System.Security.Cryptography;

namespace RetroHub.Sync.Tests;

public sealed class LocalPairingTests
{
    [Fact]
    public async Task Short_code_proves_both_sides_before_approval_and_syncs_both_directions_offline()
    {
        await using var host = TestNode.Create(autoDownloadGames: false); await using var handheld = TestNode.Create(autoDownloadGames: false);
        await using var service = new LocalPairing(host.Node, 0, IPAddress.Loopback);
        host.Node.Pairing.Enable(TimeSpan.FromMinutes(1), shortCode: true);
        string code = host.Node.Pairing.Code!;
        Assert.Matches("^[0-9]{6}$", code);
        var device = new NearbyDevice(host.Node.Catalog.DeviceId,"PC","127.0.0.1",service.Port);
        var pairing = LocalPairing.PairAsync(handheld.Node,device,code);
        await Approve(host.Node);
        await pairing;
        Assert.False(host.Node.Pairing.IsEnabled);
        Assert.Equal("127.0.0.1",host.Node.Catalog.FindPeer(handheld.Node.Catalog.DeviceId)!.LocalHost);
        Assert.Equal("127.0.0.1",handheld.Node.Catalog.FindPeer(host.Node.Catalog.DeviceId)!.LocalHost);
        string game = host.Node.Catalog.AddLocalGame("test","psp",new string('b',64),1);
        string Store(TestNode node, byte[] bytes, string? parent)
        {
            var hash=node.Node.Files.Import(bytes); node.Node.Catalog.NoteFile(hash,bytes.Length); string id=Guid.NewGuid().ToString("N");
            node.Node.Catalog.AddSnapshot(id,game,hash,node.Node.Catalog.DeviceId,parent,DateTimeOffset.UtcNow); return id;
        }
        string first=Store(host,[1,2,3],null); await handheld.Node.SyncWithAsync(host.Node.Catalog.DeviceId);
        Assert.Contains(handheld.Node.Catalog.Snapshots(game),s=>s.Id==first);
        string second=Store(handheld,[4,5,6],first); await host.Node.SyncWithAsync(handheld.Node.Catalog.DeviceId);
        Assert.Contains(host.Node.Catalog.Snapshots(game),s=>s.Id==second);
        Assert.Equal("127.0.0.1",host.Node.Catalog.FindPeer(handheld.Node.Catalog.DeviceId)!.LocalHost);
    }

    [Fact]
    public async Task Wrong_code_exhausts_five_attempts_without_exchanging_credentials()
    {
        await using var host=TestNode.Create(); await using var client=TestNode.Create();
        await using var service=new LocalPairing(host.Node,0,IPAddress.Loopback);
        host.Node.Pairing.Enable(TimeSpan.FromMinutes(1),shortCode:true);
        string code=host.Node.Pairing.Code!; string wrong=code=="000000"?"000001":"000000";
        var device=new NearbyDevice(host.Node.Catalog.DeviceId,"PC","127.0.0.1",service.Port);
        for (int i=0;i<5;i++) await Assert.ThrowsAnyAsync<IOException>(()=>LocalPairing.PairAsync(client.Node,device,wrong));
        await Assert.ThrowsAnyAsync<IOException>(()=>LocalPairing.PairAsync(client.Node,device,code));
        Assert.False(host.Node.Pairing.HasPending); Assert.Empty(host.Node.Catalog.ListPeers()); Assert.Empty(client.Node.Catalog.ListPeers());
        host.Node.Pairing.Enable(TimeSpan.FromMinutes(1),shortCode:true);
        var pairing=LocalPairing.PairAsync(client.Node,device,host.Node.Pairing.Code!); await Approve(host.Node); await pairing;
    }

    [Fact]
    public async Task Numeric_code_cannot_use_unencrypted_legacy_pairing()
    {
        await using var host=TestNode.Create(); await using var client=TestNode.Create();
        host.Node.Pairing.Enable(TimeSpan.FromMinutes(1),shortCode:true);
        var error=await Assert.ThrowsAsync<PeerException>(()=>client.Node.PairAsync("127.0.0.1",host.Node.Port,host.Node.Pairing.Code!));
        Assert.Equal(403,error.Status); Assert.False(host.Node.Pairing.HasPending); Assert.Empty(host.Node.Catalog.ListPeers());
    }

    [Fact]
    public async Task Expired_or_wrong_device_and_replayed_pairing_are_rejected()
    {
        var clock=DateTimeOffset.UtcNow;
        await using var host=TestNode.Create(()=>clock); await using var client=TestNode.Create();
        await using var service=new LocalPairing(host.Node,0,IPAddress.Loopback);
        host.Node.Pairing.Enable(TimeSpan.FromSeconds(1),shortCode:true); string expired=host.Node.Pairing.Code!; clock=clock.AddSeconds(2);
        var device=new NearbyDevice(host.Node.Catalog.DeviceId,"PC","127.0.0.1",service.Port);
        await Assert.ThrowsAnyAsync<IOException>(()=>LocalPairing.PairAsync(client.Node,device,expired));
        host.Node.Pairing.Enable(TimeSpan.FromMinutes(1),shortCode:true);
        await Assert.ThrowsAnyAsync<IOException>(()=>LocalPairing.PairAsync(client.Node,device with {DeviceId="other-device"},host.Node.Pairing.Code!));
        string code=host.Node.Pairing.Code!; var pairing=LocalPairing.PairAsync(client.Node,device,code); await Approve(host.Node); await pairing;
        await Assert.ThrowsAnyAsync<IOException>(()=>LocalPairing.PairAsync(client.Node,device,code));
    }

    [Fact]
    public async Task Nearby_pairing_remembers_Tailcat_addresses_for_later_internet_connections()
    {
        var a=new StubInternet(); var b=new StubInternet();
        await using var host=TestNode.Create(internet:a); await using var client=TestNode.Create(internet:b);
        await using var service=new LocalPairing(host.Node,0,IPAddress.Loopback);
        host.Node.Pairing.Enable(TimeSpan.FromMinutes(1),shortCode:true);
        var pair=LocalPairing.PairAsync(client.Node,new(host.Node.Catalog.DeviceId,"PC","127.0.0.1",service.Port),host.Node.Pairing.Code!);
        await Approve(host.Node); await pair;
        Assert.Equal(a.Address,await b.PeerAddressAsync(host.Node.Catalog.DeviceId));
        Assert.Equal(b.Address,await a.PeerAddressAsync(client.Node.Catalog.DeviceId));
        Assert.Equal(InternetPeer.Host(host.Node.Catalog.DeviceId),client.Node.Catalog.ListPeers().Single().MagicDns);
    }

    [Fact]
    public void Encrypted_pairing_payload_rejects_tampering_and_wrong_direction()
    {
        byte[] key=RandomNumberGenerator.GetBytes(32),payload=[1,2,3];
        byte[] message=LocalPairing.Seal(payload,key,"request");
        Assert.Equal(payload,LocalPairing.Open(message,key,"request"));
        Assert.Throws<AuthenticationTagMismatchException>(()=>LocalPairing.Open(message,key,"response"));
        message[^1]^=1; Assert.Throws<AuthenticationTagMismatchException>(()=>LocalPairing.Open(message,key,"request"));
    }
    static async Task Approve(PeerNode node)
    {
        for(int i=0;i<500&&!node.Pairing.HasPending;i++) await Task.Delay(10);
        Assert.True(node.Pairing.HasPending); Assert.Empty(node.Catalog.ListPeers()); node.Pairing.Accept();
    }
    sealed class StubInternet : ITailcatTransport
    {
        public string Address {get;}="tc"+new string('A',80)+Guid.NewGuid().ToString("N");
        readonly Dictionary<string,string> peers=new();
        public Task<Stream> ConnectAsync(string address,CancellationToken ct)=>throw new NotSupportedException();
        public Task<string?> PeerAddressAsync(string id)=>Task.FromResult(peers.GetValueOrDefault(id));
        public Task RememberPeerAsync(string id,string address) {peers[id]=address;return Task.CompletedTask;}
    }
}

public sealed class LocalDiscoveryTests
{
    [Fact]
    public async Task UDP_finds_only_visible_pairing_devices_and_uses_the_sender_address()
    {
        bool visible=false;
        await using var discovery=new LocalDiscovery("pc","Living room PC",()=>visible,8743,0);
        var endpoint=new IPEndPoint(IPAddress.Loopback,discovery.ListeningPort);
        var hidden=await LocalDiscovery.FindAsync("handheld",duration:TimeSpan.FromMilliseconds(180),testDestination:endpoint);
        Assert.Empty(hidden); visible=true;
        var found=await LocalDiscovery.FindAsync("handheld",duration:TimeSpan.FromMilliseconds(250),testDestination:endpoint);
        var peer=Assert.Single(found); Assert.Equal("Living room PC",peer.Name); Assert.Equal("127.0.0.1",peer.Host); Assert.Equal(8743,peer.PairingPort);
    }
    [Fact]
    public void Discovery_ignores_stale_malformed_and_self_packets_and_contains_no_pairing_secret()
    {
        string nonce=Guid.NewGuid().ToString("N"); var ep=new IPEndPoint(IPAddress.Loopback,8742);
        byte[] packet=LocalDiscovery.Encode("device",nonce,"pc","PC",8743);
        Assert.Null(LocalDiscovery.Decode(packet,ep,"wrong","handheld"));
        Assert.Null(LocalDiscovery.Decode(packet,ep,nonce,"pc"));
        Assert.Null(LocalDiscovery.Decode(new byte[1025],ep,nonce,"handheld"));
        Assert.Null(LocalDiscovery.Decode("{}"u8.ToArray(),ep,nonce,"handheld"));
        using var d=System.Text.Json.JsonDocument.Parse(packet);
        Assert.Equal(new[]{"protocol","kind","nonce","device","name","port"},d.RootElement.EnumerateObject().Select(p=>p.Name));
    }
}
