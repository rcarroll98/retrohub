using Android.App;
using Android.OS;
using RetroHub.Sync;
using System.Net;

namespace RetroHub.GroupSmoke;

// Separate application ID and private storage: never opens the real app's data.
[Activity(Name = "local.retrohub.groupsmoke.MainActivity", Exported = true, MainLauncher = true)]
public sealed class MainActivity : Activity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        string root = Path.Combine(FilesDir!.AbsolutePath, "check-" + Guid.NewGuid().ToString("N"));
        _ = Task.Run(async () =>
        {
            var nodes = new List<PeerNode>();
            try
            {
                PeerNode Make(string name)
                {
                    string directory = Path.Combine(root, name); Directory.CreateDirectory(directory);
                    string id = Guid.NewGuid().ToString("N");
                    var node = PeerNode.Start(new() { Catalog = Catalog.Open(Path.Combine(directory, "db"), id, name),
                        Files = new FileStore(Path.Combine(directory, "files")), Credentials = new MemoryCredentialStore(id),
                        MagicDns = "127.0.0.1", Candidates = [IPAddress.Loopback], AutoDownloadGames = false });
                    nodes.Add(node); return node;
                }
                var a = Make("a"); var b = Make("b"); var c = Make("c");
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
                async Task Pair(PeerNode target, PeerNode caller)
                {
                    target.Pairing.Enable(TimeSpan.FromSeconds(10));
                    var work = caller.PairAsync("127.0.0.1", target.Port, target.Pairing.Code!, timeout.Token);
                    while (!target.Pairing.HasPending) { timeout.Token.ThrowIfCancellationRequested(); await Task.Delay(10); }
                    target.Pairing.Accept(); await work;
                }
                await Pair(a, b); await Pair(a, c);
                await a.SyncWithAsync(b.Catalog.DeviceId, timeout.Token); await a.SyncWithAsync(c.Catalog.DeviceId, timeout.Token);
                if (b.Catalog.FindPeer(c.Catalog.DeviceId) is null || c.Catalog.FindPeer(b.Catalog.DeviceId) is null) throw new Exception("Introduction failed.");
                string game = b.Catalog.AddLocalGame("Synthetic", "ps2", new string('a', 64), 1);
                string hash = b.Files.Import(new byte[] { 1, 3, 5 }); b.Catalog.NoteFile(hash, 3);
                b.Catalog.AddSnapshot("test-save", game, hash, b.Catalog.DeviceId, null, DateTimeOffset.UtcNow);
                await c.SyncWithAsync(b.Catalog.DeviceId, timeout.Token);
                if (!c.Files.Contains(hash)) throw new Exception("Direct save sync failed.");
                await a.UnpairDeviceAsync(c.Catalog.DeviceId, timeout.Token);
                if (b.Catalog.FindPeer(c.Catalog.DeviceId) is not null || c.Catalog.ListPeers().Count != 0) throw new Exception("Removal failed.");
                Android.Util.Log.Info("RetroHubGroupSmoke", "PASS: Android public-key pairing, encrypted introductions, direct save sync, group removal.");
            }
            catch (Exception ex) { Android.Util.Log.Error("RetroHubGroupSmoke", "FAIL: " + ex); }
            finally
            {
                foreach (var node in nodes) { await node.DisposeAsync(); node.Catalog.Dispose(); }
                // root is a freshly generated child of this test APK's own FilesDir.
                if (Directory.Exists(root)) Directory.Delete(root, true);
                RunOnUiThread(Finish);
            }
        });
    }
}
