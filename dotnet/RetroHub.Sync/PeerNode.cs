namespace RetroHub.Sync;

public sealed class PeerException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

public sealed class SyncReport
{
    public int Downloaded { get; init; }
    public int Requested { get; init; }
}
public sealed record FileDownloadProgress(long Received, long Total);

public sealed class PeerNodeOptions
{
    public required Catalog Catalog { get; init; }
    public required FileStore Files { get; init; }
    public required ICredentialStore Credentials { get; init; }
    public required string MagicDns { get; init; }
    public int Port { get; init; }
    public IReadOnlyList<IPAddress>? Candidates { get; init; }
    public Func<DateTimeOffset>? Clock { get; init; }
    public int ChunkSize { get; init; } = 64 * 1024;
    public bool AutoDownloadGames { get; init; } = true;
    public ITailcatTransport? Internet { get; init; }
    public bool ListenOnAllInterfaces { get; init; }
}

public sealed partial class PeerNode : IAsyncDisposable
{
    private readonly PeerNodeOptions _options;
    private TcpPeerListener? _listener;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> _downloads = new();

    public Catalog Catalog => _options.Catalog;
    public FileStore Files => _options.Files;
    public ICredentialStore Credentials => _options.Credentials;
    internal ITailcatTransport? Internet => _options.Internet;
    public PairingMode Pairing { get; }
    public Func<DateTimeOffset> Clock { get; }
    public int ChunkSize { get; set; }
    public string MagicDns { get; set; }
    public int Port { get; private set; }
    public BindChoice? Bind => _listener?.Bind;
    public bool Listening => _listener is not null;

    private PeerNode(PeerNodeOptions options)
    {
        _options = options;
        MagicDns = options.MagicDns;
        Clock = options.Clock ?? (() => DateTimeOffset.UtcNow);
        ChunkSize = options.ChunkSize;
        Pairing = new PairingMode(Clock);
        Catalog.InitializeGroupMembers();
    }

    public static PeerNode Start(PeerNodeOptions options)
    {
        var node = new PeerNode(options);
        node.StartListening();
        return node;
    }

    public void StartListening()
    {
        if (_listener is not null) return;
        var listener = TcpPeerListener.ListenPublic(_options.Port, HandleAsync, _options.Candidates, _options.ListenOnAllInterfaces);
        _listener = listener;
        Port = listener.Endpoint.Port;
        listener.Begin();
    }

    public async Task StopListeningAsync()
    {
        if (_listener is null) return;
        var listener = _listener;
        _listener = null;
        await listener.DisposeAsync();
    }

    public async Task<PairResponse> PairAsync(string host, int port, string code, CancellationToken ct = default,
        InternetPairingInvite? invite = null)
    {
        bool internet = InternetPeer.IsHost(host);
        if (internet && (invite is null || host != InternetPeer.Host(invite.DeviceId) || invite.ExpiresAt <= Clock()
            || _options.Internet is null || !InternetPeer.IsAddress(_options.Internet.Address)))
            throw new IOException("Create or scan a current internet pairing QR code first.");
        var body = JsonSerializer.SerializeToUtf8Bytes(new PairRequest
        {
            Name = Catalog.DeviceName(Credentials.LocalDeviceId),
            PublicKey = DeviceIdentity.PublicKey(Credentials.LocalSigningKey),
            Code = code,
            DeviceId = Credentials.LocalDeviceId,
            MagicDns = internet ? InternetPeer.Host(Credentials.LocalDeviceId) : MagicDns,
            Port = internet ? InternetPeer.Port : Port,
            TailcatAddress = internet ? _options.Internet!.Address : null,
            Credential = Credentials.LocalCredential
        }, JsonOptions.Value);
        var response = await HttpExchange.SendAsync(host, port, "POST", "/v1/pair", body, null, ct,
            internet ? (_, _, token) => _options.Internet!.ConnectAsync(invite!.Address, token) : null);
        if (response.Status != 200)
            throw new PeerException(response.Status, Encoding.UTF8.GetString(response.Body));
        var peer = JsonSerializer.Deserialize(response.Body, RetroJsonContext.Default.PairResponse)
            ?? throw new PeerException(response.Status, "The pair response was empty.");
        if (peer.PublicKey is null || peer.PublicKey.Length > 0 && !DeviceIdentity.ValidPublicKey(peer.PublicKey)) throw new IOException("Invalid device public key.");
        if (!Identifiers.IsId(peer.DeviceId) || !Identifiers.IsDnsName(peer.MagicDns) || peer.Port is < 1 or > 65535 || peer.Credential.Length < 16
            || peer.DeviceId == Credentials.LocalDeviceId)
            throw new IOException("The pairing response was invalid.");
        if (internet)
        {
            if (peer.DeviceId != invite!.DeviceId || peer.MagicDns != host || peer.Port != InternetPeer.Port || peer.TailcatAddress != invite.Address)
                throw new IOException("The pairing response did not match the scanned device.");
            await _options.Internet!.RememberPeerAsync(peer.DeviceId, peer.TailcatAddress);
        }
        await Credentials.RememberPeerAsync(peer.DeviceId, peer.Credential, ct);
        Catalog.UpsertPeer(peer.DeviceId, peer.MagicDns, peer.Port, "paired");
        Catalog.SaveDeviceName(peer.DeviceId, peer.Name);
        if (peer.PublicKey.Length > 0) Catalog.SaveDevicePublicKey(peer.DeviceId, peer.PublicKey);
        ExplicitGroupPair(peer.DeviceId);
        return peer;
    }

    public async Task<IReadOnlyList<ManifestSnapshot>> SavesAsync(string host, int port, string gameId, CancellationToken ct = default)
    {
        var response = await SendSignedAsync(host, port, "GET", "/v1/saves/" + gameId, [], null, ct);
        if (response.Status != 200)
            throw new PeerException(response.Status, Encoding.UTF8.GetString(response.Body));
        return JsonSerializer.Deserialize(response.Body, RetroJsonContext.Default.ListManifestSnapshot)
            ?? [];
    }

    public async Task<SyncReport> SyncWithAsync(string peerDeviceId, CancellationToken ct = default)
    {
        var original = Catalog.FindPeer(peerDeviceId) ?? throw new PeerException(404, "That peer is not paired.");
        var peer = original;
        if (InternetPeer.IsAddress(_options.Internet?.Address)
            && InternetPeer.IsAddress(await _options.Internet!.PeerAddressAsync(peerDeviceId)))
            peer = peer with { MagicDns = InternetPeer.Host(peerDeviceId), Port = InternetPeer.Port };
        await UpgradePeerIdentityAsync(peer, ct);
        var manifest = await GetManifestAsync(peer.MagicDns, peer.Port, ct);
        if (manifest.DeviceId != peerDeviceId) throw new IOException("The connection reached a different device. Pair again.");
        await ExchangeGroupAsync(peer, ct);
        EnsurePairingCurrent(original);
        var automatic = AutomaticHashes(manifest);
        var missing = manifest.ContentHashes().Where(hash => Identifiers.IsSha256(hash) && !Files.Contains(hash) && (_options.AutoDownloadGames || automatic.Contains(hash))).Distinct().ToList();
        foreach (var hash in missing)
            await DownloadAsync(peer.MagicDns, peer.Port, hash, ct, maximumBytes: BiosLimit(manifest, hash));
        EnsurePairingCurrent(original);
        Catalog.ApplyRemote(manifest, Files.Contains);
        Catalog.ImportStates(manifest, Files);
        BiosSync.Import(manifest, Catalog, Files);
        var theirs = new HashSet<string>(manifest.ContentHashes(), StringComparer.OrdinalIgnoreCase);
        var local = Catalog.BuildManifest();
        var automaticOutgoing = AutomaticHashes(local);
        var theyNeed = Files.Hashes().Where(hash => !theirs.Contains(hash) && (_options.AutoDownloadGames || automaticOutgoing.Contains(hash))).ToList();
        await PostSyncAsync(peer, theyNeed, ct);
        await SyncCatalogFromAsync(peer, ct);
        var confirmed = await GetManifestAsync(peer.MagicDns, peer.Port, ct);
        Catalog.ConfirmStateReplicas(peerDeviceId, confirmed, Clock());
        Catalog.SetSyncState(peerDeviceId, Clock(), VersionOf(manifest));
        EnsurePairingCurrent(original);
        Catalog.UpdatePeerConnection(original, "reached", peer.MagicDns, peer.Port);
        return new SyncReport { Downloaded = missing.Count, Requested = theyNeed.Count };
    }

    void EnsurePairingCurrent(PeerRecord expected)
    {
        var current = Catalog.FindPeer(expected.DeviceId);
        if (current is null || Catalog.GroupRemoved(expected.DeviceId) || Catalog.GroupRemoved(Credentials.LocalDeviceId)
            || current.PairingStamp != expected.PairingStamp || !Credentials.TryGetPeer(expected.DeviceId, out _))
            throw new IOException("Pairing changed during sync. Retry using the current paired device.");
    }

    static HashSet<string> AutomaticHashes(ManifestDocument manifest) => manifest.Snapshots.Select(s => s.ContentHash)
        .Concat(manifest.States.Select(s => s.ContentHash)).Concat(manifest.Bios.Where(BiosSync.Valid).Take(128).Select(p => p.ContentHash))
        .ToHashSet(StringComparer.OrdinalIgnoreCase);
    static long? BiosLimit(ManifestDocument manifest, string hash) => manifest.Bios.Any(p => p.ContentHash == hash) ? BiosSync.MaximumBytes : null;

    public async Task DownloadAsync(string host, int port, string hash, CancellationToken ct = default, IProgress<FileDownloadProgress>? progress = null, long? maximumBytes = null)
    {
        if (!Identifiers.IsSha256(hash)) throw new ArgumentException("A content hash must be 64 hex characters.", nameof(hash));
        var gate = _downloads.GetOrAdd(hash, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try { await DownloadCoreAsync(host, port, hash, ct, progress, maximumBytes); }
        finally { gate.Release(); }
    }
    private async Task DownloadCoreAsync(string host, int port, string hash, CancellationToken ct, IProgress<FileDownloadProgress>? progress, long? maximumBytes)
    {
        if (!Identifiers.IsSha256(hash)) throw new ArgumentException("A content hash must be 64 hex characters.", nameof(hash));
        if (Files.Contains(hash)) return;
        var partial = Files.PartialPath(hash);
        long have = File.Exists(partial) ? new FileInfo(partial).Length : 0;
        if (maximumBytes is { } limit && have > limit) throw new IOException("BIOS download exceeds its size limit.");
        if (have > 0)
        {
            bool complete;
            await using (var existing = File.OpenRead(partial))
                complete = Convert.ToHexString(await SHA256.HashDataAsync(existing, ct)).ToLowerInvariant() == hash;
            if (complete)
            {
                Files.CommitPartial(hash); Catalog.NoteFile(hash, have);
                progress?.Report(new(have, have)); return;
            }
        }
        long total = -1;
        await using (var output = new FileStream(partial, FileMode.Append, FileAccess.Write, FileShare.Read))
        {
            while (total < 0 || have < total)
            {
                var end = have + ChunkSize - 1;
                var range = $"bytes={have}-{end}";
                var response = await SendSignedAsync(host, port, "GET", "/v1/files/" + hash, [], range, ct);
                if (response.Status is not (200 or 206))
                    throw new PeerException(response.Status, Encoding.UTF8.GetString(response.Body));
                if (response.Status == 200 && have > 0)
                    throw new IOException("The peer ignored the resume range.");
                if (response.Status == 206)
                {
                    total = ParseTotal(response.Header("Content-Range"));
                    var start = ParseStart(response.Header("Content-Range"));
                    if (start != have) throw new IOException("The peer resumed from the wrong offset.");
                }
                else
                {
                    total = response.Body.Length;
                }
                if (response.Body.Length == 0) throw new IOException("The peer sent an empty chunk.");
                if (maximumBytes is { } max && (total > max || have + response.Body.Length > max))
                    throw new IOException("BIOS download exceeds its size limit.");
                await output.WriteAsync(response.Body, ct);
                have += response.Body.Length;
                progress?.Report(new(have, total));
            }
        }
        await using var verification = new FileStream(partial, FileMode.Open, FileAccess.Read, FileShare.Read);
        var actual = Convert.ToHexString(await SHA256.HashDataAsync(verification, ct)).ToLowerInvariant();
        await verification.DisposeAsync();
        if (!string.Equals(actual, hash, StringComparison.Ordinal))
        {
            File.Delete(partial);
            throw new IOException("The downloaded bytes do not match the content hash.");
        }
        Files.CommitPartial(hash);
        Catalog.NoteFile(hash, total);
    }

    public async ValueTask DisposeAsync() => await StopListeningAsync();

    public static string VersionOf(ManifestDocument manifest)
    {
        var json = JsonSerializer.Serialize(manifest, JsonOptions.Value);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
    }

    private async Task<OutgoingResponse> HandleAsync(IncomingRequest request, CancellationToken ct)
    {
        try
        {
            if (request.Method == "POST" && request.Path == "/v1/pair")
                return await PairIncomingAsync(request, ct);
            if (!Authorize(request))
                return OutgoingResponse.Text(401, "Unauthorized", "unauthorized");
            if(SharedCatalogResponse(request) is { } catalogResponse) return catalogResponse;
            if (request.Method == "POST" && request.Path == "/v1/identity")
            {
                string caller = request.Header(RequestSigning.DeviceHeader)!;
                // The offered key is inside the authenticated body, not an
                // unsigned header that could be substituted during migration.
                var offered = JsonSerializer.Deserialize(request.Body, RetroJsonContext.Default.DeviceIdentityResponse);
                if (offered?.DeviceId != caller || !DeviceIdentity.ValidPublicKey(offered.PublicKey)
                    || !long.TryParse(request.Header(RequestSigning.TimestampHeader), out long stamp)
                    || !DeviceIdentity.Verify(offered.PublicKey, RequestSigning.Canonical(request.Method, request.Target, stamp, request.Body, request.Header("Range")), request.Header(DeviceIdentity.SignatureHeader)))
                    return OutgoingResponse.Text(401, "Unauthorized", "Invalid device identity proof.");
                string? pinned = Catalog.DevicePublicKey(caller);
                if (pinned is not null && pinned != offered.PublicKey) return OutgoingResponse.Text(401, "Unauthorized", "Device identity changed.");
                if (pinned is null) Catalog.SaveDevicePublicKey(caller, offered.PublicKey);
                string key = DeviceIdentity.PublicKey(Credentials.LocalSigningKey);
                return OutgoingResponse.Json(200, "OK", new DeviceIdentityResponse { DeviceId = Credentials.LocalDeviceId, PublicKey = key,
                    Proof = RequestSigning.Sign(Credentials.LocalCredential, Credentials.LocalDeviceId + "\n" + key) });
            }
            if (request.Method == "GET" && request.Path == "/v1/manifest")
                return OutgoingResponse.Json(200, "OK", Catalog.BuildManifest());
            if (request.Path == "/v1/device-group" && request.Method is "GET" or "POST")
                return await HandleGroupAsync(request, ct);
            if (request.Method == "GET" && request.Path.StartsWith("/v1/files/", StringComparison.Ordinal))
                return ReadFile(request);
            if (request.Method == "GET" && request.Path.StartsWith("/v1/saves/", StringComparison.Ordinal))
                return ListSaves(request);
            if (request.Method == "POST" && request.Path == "/v1/sync")
                return await PullRequestedAsync(request, ct);
            return OutgoingResponse.Text(404, "Not Found", "not found");
        }
        catch (Exception ex) when (ex is IOException or PeerException or JsonException or CryptographicException or FormatException)
        {
            return OutgoingResponse.Text(500, "Error", ex.Message);
        }
    }

    private bool Authorize(IncomingRequest request)
    {
        var deviceId = request.Header(RequestSigning.DeviceHeader);
        if (!Identifiers.IsId(deviceId)) return false;
        if (Catalog.GroupRemoved(Credentials.LocalDeviceId) || Catalog.GroupRemoved(deviceId!) || Catalog.FindPeer(deviceId!) is null) return false;
        if (!Credentials.TryGetPeer(deviceId!, out var secret)) return false;
        string? publicKey = Catalog.DevicePublicKey(deviceId!);
        if (publicKey is not null)
        {
            if (!long.TryParse(request.Header(RequestSigning.TimestampHeader), out long unix) || unix < 0 || unix > 253402300799) return false;
            var sent = DateTimeOffset.FromUnixTimeSeconds(unix);
            if (sent - Clock() > RequestSigning.Skew || Clock() - sent > RequestSigning.Skew) return false;
            return DeviceIdentity.Verify(publicKey, RequestSigning.Canonical(request.Method, request.Target, unix, request.Body, request.Header("Range")),
                request.Header(DeviceIdentity.SignatureHeader));
        }
        return RequestSigning.Verify(secret, request, Clock());
    }

    internal async Task<OutgoingResponse> PairIncomingAsync(IncomingRequest request, CancellationToken ct,
        bool secureLocal = false, string? localHost = null)
    {
        var body = JsonSerializer.Deserialize(request.Body, RetroJsonContext.Default.PairRequest);
        if (body?.PublicKey is null || body.PublicKey.Length > 0 && !DeviceIdentity.ValidPublicKey(body.PublicKey))
            return OutgoingResponse.Text(400, "Bad Request", "invalid device public key");
        if (body is null || !Identifiers.IsId(body.DeviceId) || !Identifiers.IsDnsName(body.MagicDns) || body.Port is < 1 or > 65535 || body.Credential is not { Length: >= 16 and <= 1024 } || body.Code is null)
            return OutgoingResponse.Text(400, "Bad Request", "bad request");
        bool internet = InternetPeer.IsHost(body.MagicDns);
        if (Pairing.UsesShortCode && !secureLocal)
            return OutgoingResponse.Text(403, "Forbidden", "Use nearby device pairing for this six-digit code.");
        if (internet && (body.DeviceId == Credentials.LocalDeviceId || _options.Internet is null
            || body.MagicDns != InternetPeer.Host(body.DeviceId) || body.Port != InternetPeer.Port || !InternetPeer.IsAddress(body.TailcatAddress)))
            return OutgoingResponse.Text(400, "Bad Request", "invalid internet peer");
        if (!Pairing.IsEnabled)
            return OutgoingResponse.Text(403, "Forbidden", "pairing is off");
        if (!Pairing.Matches(body.Code))
            return OutgoingResponse.Text(401, "Unauthorized", "bad code");
        var decision = await Pairing.WaitForAcceptAsync(ct);
        if (decision == PairDecision.Busy)
            return OutgoingResponse.Text(409, "Conflict", "a pair request is already waiting");
        if (decision != PairDecision.Accepted || !Pairing.IsEnabled)
        {
            Pairing.Disable();
            return OutgoingResponse.Text(403, "Forbidden", "pairing was not accepted");
        }
        if (internet) await _options.Internet!.RememberPeerAsync(body.DeviceId, body.TailcatAddress!);
        await Credentials.RememberPeerAsync(body.DeviceId, body.Credential, ct);
        Catalog.UpsertPeer(body.DeviceId, body.MagicDns, body.Port, "paired", localHost);
        Catalog.SaveDeviceName(body.DeviceId, body.Name);
        if (body.PublicKey.Length > 0) Catalog.SaveDevicePublicKey(body.DeviceId, body.PublicKey);
        ExplicitGroupPair(body.DeviceId);
        Pairing.Disable();
        return OutgoingResponse.Json(200, "OK", new PairResponse
        {
            Name = Catalog.DeviceName(Credentials.LocalDeviceId),
            PublicKey = DeviceIdentity.PublicKey(Credentials.LocalSigningKey),
            DeviceId = Credentials.LocalDeviceId,
            MagicDns = internet ? InternetPeer.Host(Credentials.LocalDeviceId) : localHost ?? MagicDns,
            Port = internet ? InternetPeer.Port : Port,
            TailcatAddress = internet ? _options.Internet!.Address : null,
            Credential = Credentials.LocalCredential
        });
    }

    private OutgoingResponse ReadFile(IncomingRequest request)
    {
        var hash = request.Path["/v1/files/".Length..];
        if (!Identifiers.IsSha256(hash) || !Files.Contains(hash))
            return OutgoingResponse.Text(404, "Not Found", "missing");
        var total = Files.Length(hash);
        if (total == 0)
            return OutgoingResponse.Text(200, "OK", "");
        if (!TryRange(request.Header("Range"), total, out var start, out var end, out var hasRange))
            return OutgoingResponse.Text(416, "Range Not Satisfiable", "bad range");
        var count = (int)(end - start + 1);
        var buffer = new byte[count];
        Files.Read(hash, start, buffer);
        var response = new OutgoingResponse
        {
            Status = hasRange ? 206 : 200,
            Reason = hasRange ? "Partial Content" : "OK",
            ContentType = "application/octet-stream",
            Body = buffer
        };
        response.Headers["Accept-Ranges"] = "bytes";
        if (hasRange)
            response.Headers["Content-Range"] = $"bytes {start}-{end}/{total}";
        return response;
    }

    private OutgoingResponse ListSaves(IncomingRequest request)
    {
        var gameId = request.Path["/v1/saves/".Length..];
        if (!Identifiers.IsId(gameId))
            return OutgoingResponse.Text(404, "Not Found", "missing");
        return OutgoingResponse.Json(200, "OK", Catalog.Snapshots(gameId).ToList());
    }

    private async Task<OutgoingResponse> PullRequestedAsync(IncomingRequest request, CancellationToken ct)
    {
        Interlocked.Increment(ref _pullField);
        var body = JsonSerializer.Deserialize(request.Body, RetroJsonContext.Default.SyncRequest);
        var caller = request.Header(RequestSigning.DeviceHeader);
        if (body is null || !Identifiers.IsId(caller))
            return OutgoingResponse.Text(400, "Bad Request", "bad request");
        var peer = Catalog.FindPeer(caller!);
        if (peer is not null && (peer.MagicDns != body.MagicDns || peer.Port != body.Port)
            && body.MagicDns == InternetPeer.Host(caller!) && body.Port == InternetPeer.Port
            && InternetPeer.IsAddress(_options.Internet?.Address)
            && InternetPeer.IsAddress(await _options.Internet!.PeerAddressAsync(caller!)))
        {
            if (Catalog.UpdatePeerConnection(peer, "paired", body.MagicDns, body.Port)) peer = Catalog.FindPeer(caller!);
        }
        if (peer is null || !string.Equals(peer.MagicDns, body.MagicDns, StringComparison.OrdinalIgnoreCase) || peer.Port != body.Port)
            return OutgoingResponse.Text(403, "Forbidden", "peer address does not match the paired device");
        var pulled = 0;
        var manifest = await GetManifestAsync(body.MagicDns, body.Port, ct);
        if (manifest.DeviceId != caller) return OutgoingResponse.Text(403, "Forbidden", "peer identity mismatch");
        var automatic = AutomaticHashes(manifest);
        foreach (var hash in body.Hashes)
        {
            if (!Identifiers.IsSha256(hash) || Files.Contains(hash)) continue;
            if (!_options.AutoDownloadGames && !automatic.Contains(hash)) continue;
            await DownloadAsync(body.MagicDns, body.Port, hash, ct, maximumBytes: BiosLimit(manifest, hash));
            pulled++;
        }
        EnsurePairingCurrent(peer);
        Catalog.ApplyRemote(manifest, Files.Contains);
        Catalog.ImportStates(manifest, Files);
        BiosSync.Import(manifest, Catalog, Files);
        Catalog.SetSyncState(caller!, Clock(), VersionOf(manifest));
        await SyncCatalogFromAsync(peer, ct);
        Catalog.ConfirmStateReplicas(caller!, manifest, Clock());
        Catalog.UpdatePeerConnection(peer, "reached");
        return OutgoingResponse.Json(200, "OK", new SyncPullResult { Pulled = pulled });
    }

    private int _pullField;
    public int PullCount
    {
        get => _pullField;
        private set => _pullField = value;
    }

    private async Task<ManifestDocument> GetManifestAsync(string host, int port, CancellationToken ct)
    {
        var response = await SendSignedAsync(host, port, "GET", "/v1/manifest", [], null, ct);
        if (response.Status != 200)
            throw new PeerException(response.Status, Encoding.UTF8.GetString(response.Body));
        return JsonSerializer.Deserialize(response.Body, RetroJsonContext.Default.ManifestDocument)
            ?? throw new PeerException(response.Status, "The manifest was empty.");
    }

    private async Task PostSyncAsync(PeerRecord peer, IReadOnlyList<string> hashes, CancellationToken ct)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(new SyncRequest
        {
            MagicDns = InternetPeer.IsHost(peer.MagicDns) ? InternetPeer.Host(Credentials.LocalDeviceId) : peer.LocalHost ?? MagicDns,
            Port = InternetPeer.IsHost(peer.MagicDns) ? InternetPeer.Port : Port,
            Hashes = hashes.ToList()
        }, JsonOptions.Value);
        var response = await SendSignedAsync(peer.MagicDns, peer.Port, "POST", "/v1/sync", body, null, ct);
        if (response.Status != 200)
            throw new PeerException(response.Status, Encoding.UTF8.GetString(response.Body));
    }

    private Task<IncomingResponse> SendSignedAsync(string host, int port, string method, string target, byte[] body, string? range, CancellationToken ct)
    {
        var headers = RequestSigning.Headers(Credentials.LocalDeviceId, Credentials.LocalCredential, method, target, body, range, Clock());
        long unix = long.Parse(headers[RequestSigning.TimestampHeader]);
        headers[DeviceIdentity.SignatureHeader] = DeviceIdentity.Sign(Credentials.LocalSigningKey, RequestSigning.Canonical(method, target, unix, body, range));
        if (!string.IsNullOrEmpty(range)) headers["Range"] = range;
        return HttpExchange.SendAsync(host, port, method, target, body, headers, ct,
            InternetPeer.IsHost(host) ? ConnectInternetAsync : null);
    }

    async Task<Stream> ConnectInternetAsync(string host, int port, CancellationToken ct)
    {
        if (_options.Internet is null || port != InternetPeer.Port) throw new IOException("Internet sync is disabled.");
        var address = await _options.Internet.PeerAddressAsync(host[..^8]);
        if (address is null) throw new IOException("Pair this device again using an internet QR code.");
        return await _options.Internet.ConnectAsync(address, ct);
    }

    private static bool TryRange(string? header, long total, out long start, out long end, out bool present)
    {
        start = 0;
        end = total - 1;
        present = !string.IsNullOrWhiteSpace(header);
        if (!present) return total > 0;
        if (!header!.StartsWith("bytes=", StringComparison.Ordinal)) return false;
        var spec = header["bytes=".Length..];
        var dash = spec.IndexOf('-');
        if (dash <= 0 || !long.TryParse(spec[..dash], out start)) return false;
        var endText = spec[(dash + 1)..];
        if (endText.Length == 0) end = total - 1;
        else if (!long.TryParse(endText, out end)) return false;
        if (start < 0 || end < start || start >= total) return false;
        if (end >= total) end = total - 1;
        return true;
    }

    private static long ParseTotal(string? header)
    {
        var slash = header?.LastIndexOf('/') ?? -1;
        if (slash < 0 || !long.TryParse(header![(slash + 1)..], out var total))
            throw new IOException("The content range did not include a total size.");
        return total;
    }

    private static long ParseStart(string? header)
    {
        var bytes = header?.StartsWith("bytes ", StringComparison.Ordinal) == true ? header["bytes ".Length..] : header;
        var dash = bytes?.IndexOf('-') ?? -1;
        if (dash <= 0 || !long.TryParse(bytes![..dash], out var start))
            throw new IOException("The content range did not include a start offset.");
        return start;
    }
}
