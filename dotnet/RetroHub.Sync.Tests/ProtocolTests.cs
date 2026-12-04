using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;

namespace RetroHub.Sync.Tests;

public sealed class BindAddressTests
{
    [Fact]
    public void Tailscale_address_wins_over_a_lan_address()
    {
        var choice = BindAddress.Choose(
        [
            IPAddress.Parse("192.168.1.9"),
            IPAddress.Parse("100.64.1.2"),
            IPAddress.Loopback
        ]);
        Assert.Equal(IPAddress.Parse("100.64.1.2"), choice.Address);
        Assert.True(choice.UsedTailscale);
        Assert.Equal("tailscale", choice.Note);
    }

    [Theory]
    [InlineData("100.64.0.1", true)]
    [InlineData("100.127.255.255", true)]
    [InlineData("100.63.1.1", false)]
    [InlineData("100.128.0.1", false)]
    [InlineData("192.168.0.8", false)]
    public void Tailscale_range_is_the_carrier_grade_block(string text, bool expected) =>
        Assert.Equal(expected, BindAddress.IsTailscale(IPAddress.Parse(text)));

    [Fact]
    public void A_lan_address_is_the_fallback_when_tailscale_is_absent()
    {
        var choice = BindAddress.Choose([IPAddress.Parse("10.0.0.4"), IPAddress.Loopback]);
        Assert.Equal(IPAddress.Parse("10.0.0.4"), choice.Address);
        Assert.False(choice.UsedTailscale);
        Assert.Equal("fallback", choice.Note);
    }

    [Fact]
    public void Loopback_is_used_when_no_other_address_exists()
    {
        var choice = BindAddress.Choose([]);
        Assert.Equal(IPAddress.Loopback, choice.Address);
        Assert.Equal("loopback", choice.Note);
    }
}

public sealed class ProofTests
{
    [Fact]
    public async Task Mac_and_phone_each_serve_and_retrieve_the_fixed_payload()
    {
        await using var mac = ProofServer.Start(0, [IPAddress.Loopback]);
        await using var phone = ProofServer.Start(0, [IPAddress.Loopback]);

        var fromPhone = await ProofServer.FetchAsync("127.0.0.1", phone.Endpoint.Port);
        var fromMac = await ProofServer.FetchAsync("127.0.0.1", mac.Endpoint.Port);

        Assert.Equal(200, fromPhone.Status);
        Assert.Equal(200, fromMac.Status);
        Assert.Equal(ProofServer.Payload, Encoding.ASCII.GetString(fromPhone.Body));
        Assert.Equal(ProofServer.Payload, Encoding.ASCII.GetString(fromMac.Body));
        Assert.Contains("127.0.0.1", fromPhone.Bind, StringComparison.Ordinal);
        Assert.Contains("127.0.0.1", fromMac.Bind, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unbindable_tailscale_address_falls_back_and_still_serves()
    {
        await using var server = ProofServer.Start(0, [IPAddress.Parse("100.64.1.2")]);
        Assert.False(server.Bind.UsedTailscale);
        Assert.Contains("fallback", server.Bind.Note, StringComparison.Ordinal);
        var fetch = await ProofServer.FetchAsync("127.0.0.1", server.Endpoint.Port);
        Assert.Equal(ProofServer.Payload, Encoding.ASCII.GetString(fetch.Body));
    }

    [Fact]
    public async Task A_stopped_listener_is_not_a_server()
    {
        var server = ProofServer.Start(0, [IPAddress.Loopback]);
        var port = server.Endpoint.Port;
        await server.DisposeAsync();
        await Assert.ThrowsAnyAsync<System.Net.Sockets.SocketException>(() => ProofServer.FetchAsync("127.0.0.1", port));
    }
}

public sealed class PairingTests
{
    [Fact]
    public async Task Pairing_exchanges_credentials_only_after_confirmation_and_then_turns_off()
    {
        await using var mac = TestNode.Create();
        await using var phone = TestNode.Create();
        mac.Node.Pairing.Enable(TimeSpan.FromMinutes(1));
        var code = mac.Node.Pairing.Code!;

        var pairing = phone.Node.PairAsync("127.0.0.1", mac.Node.Port, code);
        await WaitUntil(() => mac.Node.Pairing.HasPending);
        mac.Node.Pairing.Accept();
        var response = await pairing;

        Assert.Equal(mac.Node.Credentials.LocalDeviceId, response.DeviceId);
        Assert.False(mac.Node.Pairing.IsEnabled);
        Assert.Null(mac.Node.Pairing.Code);
        Assert.True(mac.Node.Credentials.TryGetPeer(phone.Node.Credentials.LocalDeviceId, out _));
        Assert.True(phone.Node.Credentials.TryGetPeer(mac.Node.Credentials.LocalDeviceId, out _));

        var again = await HttpExchange.SendAsync(
            "127.0.0.1",
            mac.Node.Port,
            "POST",
            "/v1/pair",
            JsonSerializer.SerializeToUtf8Bytes(new PairRequest
            {
                Code = code,
                DeviceId = phone.Node.Credentials.LocalDeviceId,
                MagicDns = "127.0.0.1",
                Port = phone.Node.Port,
                Credential = phone.Node.Credentials.LocalCredential
            }, JsonOptions.Value),
            null,
            CancellationToken.None);
        Assert.Equal(403, again.Status);
    }

    [Fact]
    public async Task A_missing_confirmation_rejects_the_code()
    {
        await using var mac = TestNode.Create();
        mac.Node.Pairing.Enable(TimeSpan.FromMilliseconds(400));
        var error = await Assert.ThrowsAsync<PeerException>(() =>
            mac.Node.PairAsync("127.0.0.1", mac.Node.Port, mac.Node.Pairing.Code!));
        Assert.Equal(403, error.Status);
        Assert.False(mac.Node.Pairing.IsEnabled);
    }

    [Fact]
    public async Task Routes_reject_a_missing_or_revoked_credential()
    {
        await using var mac = TestNode.Create();
        await using var phone = TestNode.Create();
        var unsigned = await HttpExchange.SendAsync("127.0.0.1", mac.Node.Port, "GET", "/v1/manifest", [], null, CancellationToken.None);
        Assert.Equal(401, unsigned.Status);

        await TestNode.Pair(mac, phone);
        var signed = await SignedGet(phone, mac, "/v1/manifest");
        Assert.Equal(200, signed.Status);
        Assert.Equal(0, mac.Node.Files.Reads);
        Assert.Equal(0, mac.Node.PullCount);

        await mac.Node.Credentials.RevokeAsync(phone.Node.Credentials.LocalDeviceId);
        mac.Node.Catalog.RemovePeer(phone.Node.Credentials.LocalDeviceId);
        var revoked = await SignedGet(phone, mac, "/v1/manifest");
        Assert.Equal(401, revoked.Status);
    }

    [Fact]
    public async Task A_stale_signature_is_rejected()
    {
        await using var mac = TestNode.Create();
        await using var phone = TestNode.Create();
        await TestNode.Pair(mac, phone);
        var headers = RequestSigning.Headers(
            phone.Node.Credentials.LocalDeviceId,
            phone.Node.Credentials.LocalCredential,
            "GET",
            "/v1/manifest",
            [],
            null,
            DateTimeOffset.UtcNow.AddMinutes(-30));
        headers[DeviceIdentity.SignatureHeader] = DeviceIdentity.Sign(phone.Node.Credentials.LocalSigningKey,
            RequestSigning.Canonical("GET", "/v1/manifest", long.Parse(headers[RequestSigning.TimestampHeader]), [], null));
        var response = await HttpExchange.SendAsync("127.0.0.1", mac.Node.Port, "GET", "/v1/manifest", [], headers, CancellationToken.None);
        Assert.Equal(401, response.Status);
    }

    private static Task<IncomingResponse> SignedGet(TestNode from, TestNode to, string path)
    {
        var headers = RequestSigning.Headers(
            from.Node.Credentials.LocalDeviceId,
            from.Node.Credentials.LocalCredential,
            "GET",
            path,
            [],
            null,
            DateTimeOffset.UtcNow);
        headers[DeviceIdentity.SignatureHeader] = DeviceIdentity.Sign(from.Node.Credentials.LocalSigningKey,
            RequestSigning.Canonical("GET", path, long.Parse(headers[RequestSigning.TimestampHeader]), [], null));
        return HttpExchange.SendAsync("127.0.0.1", to.Node.Port, "GET", path, [], headers, CancellationToken.None);
    }

    private static async Task WaitUntil(Func<bool> ready)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!ready() && DateTime.UtcNow < until)
            await Task.Delay(10);
        Assert.True(ready());
    }
}

public sealed class TransferTests
{
    [Fact]
    public async Task Chunked_download_resumes_and_checks_the_hash()
    {
        await using var mac = TestNode.Create();
        await using var phone = TestNode.Create();
        mac.Node.ChunkSize = 4;
        var payload = Encoding.ASCII.GetBytes("retrohub-homebrew-rom");
        var hash = mac.Node.Files.Import(payload);
        mac.Node.Catalog.AddLocalGame("Homebrew", "gba", hash, payload.Length);
        phone.Node.Files.SeedPartial(hash, payload[..4]);
        await TestNode.Pair(mac, phone);

        await phone.Node.DownloadAsync("127.0.0.1", mac.Node.Port, hash);
        Assert.True(phone.Node.Files.Contains(hash));
        var stored = new byte[payload.Length];
        phone.Node.Files.Read(hash, 0, stored);
        Assert.Equal(payload, stored);
    }

    [Fact]
    public async Task A_hash_mismatch_deletes_the_partial_download()
    {
        await using var mac = TestNode.Create();
        await using var phone = TestNode.Create();
        var hash = new string('a', 64);
        mac.Node.Files.PlaceUnchecked(hash, "not-the-hash"u8.ToArray());
        await TestNode.Pair(mac, phone);

        await Assert.ThrowsAsync<IOException>(() => phone.Node.DownloadAsync("127.0.0.1", mac.Node.Port, hash));
        Assert.False(phone.Node.Files.Contains(hash));
        Assert.False(File.Exists(phone.Node.Files.PartialPath(hash)));
    }
}

public sealed class CatalogTests
{
    [Fact]
    public void The_library_lists_a_local_game_with_no_network()
    {
        var root = Directory.CreateTempSubdirectory("retrohub-catalog-").FullName;
        try
        {
            var id = Guid.NewGuid().ToString("N");
            using (var catalog = Catalog.Open(Path.Combine(root, "retrohub.db"), id, "mac"))
            {
                catalog.AddLocalGame("Homebrew", "gba", new string('b', 64), 12);
            }
            using var reopened = Catalog.Open(Path.Combine(root, "retrohub.db"), id, "mac");
            var library = reopened.Library();
            var game = Assert.Single(library);
            Assert.Equal("Homebrew", game.Title);
            Assert.True(game.Local);
            Assert.Equal("Available locally", game.Availability);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void A_remote_game_is_shown_on_the_peer_that_has_it()
    {
        var root = Directory.CreateTempSubdirectory("retrohub-remote-").FullName;
        try
        {
            var id = Guid.NewGuid().ToString("N");
            var peer = Guid.NewGuid().ToString("N");
            using var catalog = Catalog.Open(Path.Combine(root, "retrohub.db"), id, "phone");
            catalog.UpsertPeer(peer, "mac.tail.ts.net", 8740, "paired");
            catalog.ApplyRemote(new ManifestDocument
            {
                DeviceId = peer,
                Games =
                [
                    new ManifestGame
                    {
                        Id = Guid.NewGuid().ToString("N"),
                        Title = "Homebrew",
                        System = "gba",
                        Sha256 = new string('c', 64),
                        Size = 8
                    }
                ]
            }, _ => false);
            var game = Assert.Single(catalog.Library());
            Assert.False(game.Local);
            Assert.Equal("On mac.tail.ts.net", game.Availability);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}

public sealed class AncestryTests
{
    [Fact]
    public void Divergence_across_generations_keeps_a_common_ancestor()
    {
        var parents = new Dictionary<string, IReadOnlyList<string>>
        {
            ["s1"] = ["s0"],
            ["s2"] = ["s1"],
            ["s3"] = ["s1"],
            ["s4"] = ["s2"],
            ["s5"] = ["s3"]
        };
        Assert.Equal("s1", Ancestry.CommonAncestor("s4", "s5", parents));
        Assert.True(Ancestry.Branched("s4", "s5", parents));
        Assert.False(Ancestry.Branched("s4", "s2", parents));
        Assert.True(Ancestry.IsStrictAncestor("s0", "s5", parents));
    }

    [Fact]
    public async Task Both_branches_are_kept_and_either_device_can_fetch_them()
    {
        await using var mac = TestNode.Create();
        await using var phone = TestNode.Create();
        mac.Node.ChunkSize = 8;
        phone.Node.ChunkSize = 8;
        var game = SeedGame(mac, "root-save"u8.ToArray(), out var rootHash);
        var rootSnapshot = Guid.NewGuid().ToString("N");
        mac.Node.Catalog.AddSnapshot(rootSnapshot, game, rootHash, mac.Node.Credentials.LocalDeviceId, null, DateTimeOffset.UnixEpoch);
        await TestNode.Pair(mac, phone);
        await phone.Node.SyncWithAsync(mac.Node.Credentials.LocalDeviceId);

        var macBranch = AddSave(mac, game, rootSnapshot, "mac-branch"u8.ToArray());
        var phoneBranch = AddSave(phone, game, rootSnapshot, "phone-branch"u8.ToArray());
        await mac.Node.SyncWithAsync(phone.Node.Credentials.LocalDeviceId);

        Assert.Single(mac.Node.Catalog.Conflicts(game));
        Assert.Single(phone.Node.Catalog.Conflicts(game));
        Assert.True(mac.Node.Files.Contains(macBranch));
        Assert.True(mac.Node.Files.Contains(phoneBranch));
        Assert.True(phone.Node.Files.Contains(macBranch));
        Assert.True(phone.Node.Files.Contains(phoneBranch));

        var onMac = await phone.Node.SavesAsync("127.0.0.1", mac.Node.Port, game);
        var onPhone = await mac.Node.SavesAsync("127.0.0.1", phone.Node.Port, game);
        Assert.Contains(onMac, snapshot => snapshot.ContentHash == macBranch);
        Assert.Contains(onMac, snapshot => snapshot.ContentHash == phoneBranch);
        Assert.Contains(onPhone, snapshot => snapshot.ContentHash == macBranch);
        Assert.Contains(onPhone, snapshot => snapshot.ContentHash == phoneBranch);
    }

    [Fact]
    public async Task A_snapshot_is_copied_when_the_peer_already_has_the_bytes()
    {
        await using var mac = TestNode.Create();
        await using var phone = TestNode.Create();
        var game = SeedGame(mac, "shared-save"u8.ToArray(), out var hash);
        var romHash = phone.Node.Files.Import("homebrew-rom"u8.ToArray());
        phone.Node.Catalog.NoteFile(romHash, "homebrew-rom"u8.Length);
        phone.Node.Files.Import("shared-save"u8.ToArray());
        phone.Node.Catalog.NoteFile(hash, "shared-save"u8.Length);
        var snapshot = Guid.NewGuid().ToString("N");
        mac.Node.Catalog.AddSnapshot(snapshot, game, hash, mac.Node.Credentials.LocalDeviceId, null, DateTimeOffset.UnixEpoch);
        await TestNode.Pair(mac, phone);

        await mac.Node.SyncWithAsync(phone.Node.Credentials.LocalDeviceId);

        var copies = phone.Node.Catalog.Snapshots(game);
        Assert.Contains(copies, item => item.Id == snapshot && item.ContentHash == hash);
    }

    private static string SeedGame(TestNode node, byte[] save, out string hash)
    {
        var rom = node.Node.Files.Import("homebrew-rom"u8.ToArray());
        var game = node.Node.Catalog.AddLocalGame("Homebrew", "gba", rom, 13);
        hash = node.Node.Files.Import(save);
        return game;
    }

    private static string AddSave(TestNode node, string game, string parent, byte[] bytes)
    {
        var hash = node.Node.Files.Import(bytes);
        node.Node.Catalog.NoteFile(hash, bytes.Length);
        node.Node.Catalog.AddSnapshot(Guid.NewGuid().ToString("N"), game, hash, node.Node.Credentials.LocalDeviceId, parent, DateTimeOffset.UtcNow);
        return hash;
    }
}

public sealed class HostProofTests
{
    [Fact]
    public void Launch_arguments_name_the_core_rom_and_save_directory()
    {
        var info = HostProof.CreateStartInfo(new HostProofRequest("/tmp/retrohub-host", "/tmp/core", "/tmp/game.rom", "/tmp/saves"));
        Assert.Equal(new[] { "--core", "/tmp/core", "--rom", "/tmp/game.rom", "--save-dir", "/tmp/saves" }, info.ArgumentList);
    }

    [Fact]
    public async Task The_host_opens_a_window_and_leaves_the_save_file()
    {
        var root = RepoRoot();
        var host = Path.Combine(root, "runtime", "host", "retrohub-host");
        var work = Directory.CreateTempSubdirectory("retrohub-host-").FullName;
        try
        {
            var core = Path.Combine(work, "libstubcore.dylib");
            var source = Path.Combine(root, "dotnet", "RetroHub.Sync.Tests", "fixtures", "stub_core.c");
            var compile = Process.Start(new ProcessStartInfo("cc", $"-dynamiclib -o \"{core}\" \"{source}\"")
            {
                RedirectStandardError = true,
                UseShellExecute = false
            });
            Assert.NotNull(compile);
            await compile!.WaitForExitAsync();
            Assert.Equal(0, compile.ExitCode);
            var rom = Path.Combine(work, "homebrew.rom");
            await File.WriteAllBytesAsync(rom, "homebrew"u8.ToArray());
            var saves = Path.Combine(work, "saves");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var result = await HostProof.RunAsync(new HostProofRequest(host, core, rom, saves), timeout.Token);
            Assert.True(result.Started, result.Detail);
            Assert.True(result.WindowOpened, result.Detail);
            Assert.Equal(0, result.ExitCode);
            Assert.Contains("stub.sav", result.SaveFiles);
        }
        finally
        {
            Directory.Delete(work, true);
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "runtime", "host", "host.c")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not find the RetroHub repository.");
    }
}

internal sealed class TestNode : IAsyncDisposable
{
    public static TestNode Create(Func<DateTimeOffset>? clock = null, bool autoDownloadGames = true, ITailcatTransport? internet = null)
    {
        var root = Directory.CreateTempSubdirectory("retrohub-node-").FullName;
        var id = Guid.NewGuid().ToString("N");
        var catalog = Catalog.Open(Path.Combine(root, "retrohub.db"), id, "test");
        var files = new FileStore(Path.Combine(root, "files"));
        files.FindIndexedFile = catalog.IndexedFile;
        var node = PeerNode.Start(new PeerNodeOptions
        {
            Catalog = catalog,
            Files = files,
            Credentials = new MemoryCredentialStore(id),
            MagicDns = "127.0.0.1",
            Port = 0,
            Candidates = [IPAddress.Loopback],
            Clock = clock,
            ChunkSize = 64 * 1024,
            AutoDownloadGames = autoDownloadGames,
            Internet = internet
        });
        return new TestNode(root, node);
    }

    public static async Task Pair(TestNode left, TestNode right)
    {
        left.Node.Pairing.Enable(TimeSpan.FromMinutes(1));
        var pairing = right.Node.PairAsync("127.0.0.1", left.Node.Port, left.Node.Pairing.Code!);
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!left.Node.Pairing.HasPending && DateTime.UtcNow < until)
            await Task.Delay(10);
        Assert.True(left.Node.Pairing.HasPending);
        left.Node.Pairing.Accept();
        await pairing;
    }

    private TestNode(string root, PeerNode node)
    {
        Root = root;
        Node = node;
    }

    public string Root { get; }
    public PeerNode Node { get; }

    public async ValueTask DisposeAsync()
    {
        await Node.DisposeAsync();
        Node.Catalog.Dispose();
        try
        {
            Directory.Delete(Root, true);
        }
        catch (IOException)
        {
        }
    }
}
