using System.Net;
using RetroHub.Sync;

// Real Tailcat relay bootstrap + signed RetroHub pairing and save transfers.
// Isolated temp catalogs, random identities, synthetic bytes. No user data.
string library = Path.GetFullPath(args.Length > 0 ? args[0] : "native/build/tailcat");
if (args.Length > 1 && args[1] == "--discover-nearby")
{
    var devices = await LocalDiscovery.FindAsync(Guid.NewGuid().ToString("N"));
    foreach (var device in devices) Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(device));
    Console.WriteLine("Nearby discovery count: " + devices.Count); return;
}
if (args.Length > 5 && args[1] == "--pair-nearby")
{
    await using var proof = Node.Create(library); await proof.Peer.StopListeningAsync();
    Console.WriteLine("Temporary setup test identity: " + proof.Catalog.DeviceId);
    await LocalPairing.PairAsync(proof.Peer, new(args[2],"Phone",args[3],int.Parse(args[4])),args[5]);
    Console.WriteLine("Physical phone SRP pairing and approval succeeded. Test sync API stayed closed."); return;
}
if (args.Length > 1 && args[1] == "--serve-nearby")
{
    await using var proof = Node.Create(library);
    // Shut the normal sync API down: this proof can pair but can never read or
    // request real game/save files from the phone.
    await proof.Peer.StopListeningAsync();
    await using var nearbyPairing = new LocalPairing(proof.Peer, 0);
    proof.Peer.Pairing.Enable(TimeSpan.FromMinutes(3), shortCode: true);
    await using var discovery = new LocalDiscovery(proof.Catalog.DeviceId, "RetroHub setup test", () => proof.Peer.Pairing.IsEnabled, nearbyPairing.Port);
    Console.WriteLine("Temporary setup test identity: " + proof.Catalog.DeviceId);
    Console.WriteLine("Temporary six-digit setup code: " + proof.Peer.Pairing.Code);
    for (int i=0; i<1800 && !proof.Peer.Pairing.HasPending; i++) await Task.Delay(100);
    if (!proof.Peer.Pairing.HasPending) throw new Exception("No physical device pairing request arrived.");
    proof.Peer.Pairing.Accept();
    for (int i=0; i<100 && proof.Catalog.ListPeers().Count==0; i++) await Task.Delay(20);
    await Task.Delay(500);
    if (proof.Catalog.ListPeers().Count==0) throw new Exception("Pairing was not stored.");
    Console.WriteLine("Physical device SRP pairing and approval succeeded. Sync API stayed closed.");
    return;
}
if (args.Length > 1 && args[1] == "--serve-phone")
{
    var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    await using var listener = TcpPeerListener.Start(0, (request, _) =>
    {
        ready.TrySetResult();
        return Task.FromResult(OutgoingResponse.Text(200,"OK","retrohub-tailcat-phone-proof"));
    }, [IPAddress.Loopback]);
    var secrets = new Dictionary<string,string>();
    await using var tunnel = new TailcatTransport(k=>Task.FromResult(secrets.GetValueOrDefault(k)),(k,v)=>{ secrets[k]=v; return Task.CompletedTask; },library);
    await tunnel.StartAsync("127.0.0.1",listener.Endpoint.Port);
    string addressFile = Path.Combine(library,"android-smoke-address.json");
    using (var file=File.Create(addressFile)) using (var writer=new System.Text.Json.Utf8JsonWriter(file))
    { writer.WriteStartObject(); writer.WriteString("address",tunnel.Address); writer.WriteEndObject(); }
    Console.WriteLine("Isolated phone proof listener ready; no user files are served.");
    try { await ready.Task.WaitAsync(TimeSpan.FromMinutes(3)); await Task.Delay(2000); Console.WriteLine("Phone request reached the PC over Tailcat."); }
    finally { File.Delete(addressFile); }
    return;
}
await using var left = Node.Create(library);
await using var right = Node.Create(library);
await left.Transport.StartAsync("127.0.0.1", left.Peer.Port);
await right.Transport.StartAsync("127.0.0.1", right.Peer.Port);
Console.WriteLine("Two isolated Tailcat listeners bootstrapped successfully.");
left.Peer.Pairing.Enable(TimeSpan.FromMinutes(1));
var invite = new InternetPairingInvite(left.Catalog.DeviceId, left.Transport.Address, left.Peer.Pairing.Code!, DateTimeOffset.UtcNow.AddMinutes(1));
var pairing = right.Peer.PairAsync(InternetPeer.Host(invite.DeviceId), InternetPeer.Port, invite.Code, invite: invite);
for (int i=0;i<400 && !left.Peer.Pairing.HasPending;i++) { if (pairing.IsCompleted) await pairing; await Task.Delay(100); }
if (!left.Peer.Pairing.HasPending) throw new Exception("Pairing request never reached listener.");
left.Peer.Pairing.Accept(); await pairing;
Console.WriteLine("Pairing approval and QR identity binding passed.");
byte[] payload = System.Security.Cryptography.RandomNumberGenerator.GetBytes(250000);
string hash = left.Files.Import(payload); left.Catalog.NoteFile(hash,payload.Length);
string game = left.Catalog.AddLocalGame("network test","psp",new string('c',64),1);
string first = Guid.NewGuid().ToString("N"); left.Catalog.AddSnapshot(first,game,hash,left.Catalog.DeviceId,null,DateTimeOffset.UtcNow);
await right.Peer.SyncWithAsync(left.Catalog.DeviceId);
if (!right.Files.Contains(hash) || !right.Catalog.Snapshots(game).Any(s=>s.Id==first)) throw new Exception("Save download failed.");
byte[] changed = [4,5,6]; string updated = right.Files.Import(changed); right.Catalog.NoteFile(updated,changed.Length);
string second = Guid.NewGuid().ToString("N"); right.Catalog.AddSnapshot(second,game,updated,right.Catalog.DeviceId,first,DateTimeOffset.UtcNow);
await left.Peer.SyncWithAsync(right.Catalog.DeviceId);
if (!left.Files.Contains(updated) || !left.Catalog.Snapshots(game).Any(s=>s.Id==second)) throw new Exception("Reverse save download failed.");
Console.WriteLine("Hash-verified normal saves synced both ways over real Tailcat tunnels.");
await left.Transport.DisposeAsync();
await left.Transport.StartAsync("127.0.0.1",left.Peer.Port);
if (left.Transport.Address != invite.Address) throw new Exception("Restart changed paired address.");
await right.Peer.SyncWithAsync(left.Catalog.DeviceId);
Console.WriteLine("Persisted identity survived restart and the paired device reconnected.");

sealed class Node : IAsyncDisposable
{
    public required Catalog Catalog; public required FileStore Files; public required PeerNode Peer; public required TailcatTransport Transport; public required string Root;
    public static Node Create(string library)
    {
        var secrets = new System.Collections.Concurrent.ConcurrentDictionary<string,string>();
        var t = new TailcatTransport(k=>Task.FromResult(secrets.GetValueOrDefault(k)),(k,v)=>{ secrets[k]=v; return Task.CompletedTask; },library);
        string root=Directory.CreateTempSubdirectory("retrohub-tailcat-smoke-").FullName; string id=Guid.NewGuid().ToString("N");
        var c=Catalog.Open(Path.Combine(root,"db"),id,"smoke"); var f=new FileStore(Path.Combine(root,"files"));
        var p=PeerNode.Start(new PeerNodeOptions { Catalog=c,Files=f,Credentials=new MemoryCredentialStore(id),MagicDns="127.0.0.1",Candidates=[IPAddress.Loopback],Internet=t,AutoDownloadGames=false,ChunkSize=65536 });
        return new Node { Catalog=c,Files=f,Peer=p,Transport=t,Root=root };
    }
    public async ValueTask DisposeAsync() { await Transport.DisposeAsync(); await Peer.DisposeAsync(); Catalog.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(Root,true); }
}
