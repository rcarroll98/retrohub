using System.Buffers.Binary;
using SecureRemotePassword;

namespace RetroHub.Sync;

// SRP-6a authenticates the short PIN without transmitting it or a password
// verifier. Credentials are exchanged only after mutual proof, inside AES-GCM.
public sealed class LocalPairing : IAsyncDisposable
{
    readonly PeerNode _node;
    readonly TcpListener _listener;
    readonly CancellationTokenSource _stop = new();
    readonly SemaphoreSlim _slots = new(2, 2);
    readonly Task _loop;
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    static SrpParameters Parameters() => SrpParameters.Create3072<SHA256>();

    public LocalPairing(PeerNode node, int port = 8743, IPAddress? bind = null)
    {
        _node = node; _listener = new TcpListener(bind ?? IPAddress.Any, port); _listener.Start();
        _loop = Task.Run(async () =>
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                    if (!_slots.Wait(0)) { client.Dispose(); continue; }
                    _ = ServeAsync(client);
                }
                catch (OperationCanceledException) { break; }
                catch (SocketException) { if (_stop.IsCancellationRequested) break; }
            }
        });
    }

    async Task ServeAsync(TcpClient tcp)
    {
        using (tcp)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                var stream = tcp.GetStream(); var ct = timeout.Token;
                using var hello = await ReadJson(stream, ct); var h = hello.RootElement;
                string target = Value(h, "target"), caller = Value(h, "caller"), a = Hex(h, "public", 768);
                if (target != _node.Credentials.LocalDeviceId || !Identifiers.IsId(caller) || caller == target) return;
                string? code = _node.Pairing.ReserveShortAttempt(); if (code is null) return;
                var clientMath = new SrpClient(Parameters()); var server = new SrpServer(Parameters());
                string username = "retrohub-lan-v1:" + target + ":" + caller;
                string salt = clientMath.GenerateSalt();
                string verifier = clientMath.DeriveVerifier(clientMath.DerivePrivateKey(salt, username, code));
                var ephemeral = server.GenerateEphemeral(verifier);
                bool internet = InternetPeer.IsAddress(_node.Internet?.Address);
                await WriteJson(stream, ct, ("salt", salt), ("public", ephemeral.Public), ("internet", internet ? "1" : "0"));
                using var proof = await ReadJson(stream, ct);
                var session = server.DeriveSession(ephemeral.Secret, a, salt, username, verifier, Hex(proof.RootElement, "proof", 64));
                await WriteJson(stream, ct, ("proof", session.Proof));
                byte[] key = SessionKey(session.Key);
                try
                {
                    byte[] payload = Open(await ReadFrame(stream, ct), key, username + ":request");
                    var body = JsonSerializer.Deserialize(payload, RetroJsonContext.Default.PairRequest);
                    if (body is null || body.DeviceId != caller) return;
                    body.Code = code;
                    bool useInternet = InternetPeer.IsHost(body.MagicDns);
                    if (useInternet && !internet) return;
                    string localHost = ((IPEndPoint)tcp.Client.LocalEndPoint!).Address.ToString();
                    if (!useInternet) body.MagicDns = ((IPEndPoint)tcp.Client.RemoteEndPoint!).Address.ToString();
                    timeout.CancelAfter(_node.Pairing.Remaining() + TimeSpan.FromSeconds(2));
                    var request = new IncomingRequest { Method = "POST", Target = "/v1/pair", Path = "/v1/pair", Headers = new(),
                        Body = JsonSerializer.SerializeToUtf8Bytes(body, JsonOptions.Value) };
                    var response = await _node.PairIncomingAsync(request, ct, secureLocal: true, localHost: useInternet ? null : localHost);
                    // Even rejection messages remain inside the authenticated channel.
                    byte[] envelope = new byte[4 + response.Body.Length];
                    BinaryPrimitives.WriteInt32BigEndian(envelope, response.Status); response.Body.CopyTo(envelope, 4);
                    await WriteFrame(stream, Seal(envelope, key, username + ":response"), ct);
                }
                finally { CryptographicOperations.ZeroMemory(key); }
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or JsonException
                or ArgumentException or InvalidOperationException or System.Security.SecurityException or CryptographicException or FormatException or KeyNotFoundException) { }
            finally { _slots.Release(); }
        }
    }

    public static async Task PairAsync(PeerNode node, NearbyDevice device, string code, CancellationToken ct = default)
    {
        if (code.Length != 6 || !code.All(char.IsAsciiDigit)) throw new IOException("Enter the six-digit code shown on the other device.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromMinutes(2));
        using var tcp = new TcpClient(AddressFamily.InterNetwork);
        try
        {
            using (var connect = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token))
            { connect.CancelAfter(TimeSpan.FromSeconds(8)); await tcp.ConnectAsync(device.Host, device.PairingPort, connect.Token); }
            var stream = tcp.GetStream(); string caller = node.Credentials.LocalDeviceId;
            string username = "retrohub-lan-v1:" + device.DeviceId + ":" + caller;
            var client = new SrpClient(Parameters()); var ephemeral = client.GenerateEphemeral();
            await WriteJson(stream, timeout.Token, ("target", device.DeviceId), ("caller", caller), ("public", ephemeral.Public));
            using var challenge = await ReadJson(stream, timeout.Token); var c = challenge.RootElement;
            string salt = Hex(c, "salt", 64);
            var session = client.DeriveSession(ephemeral.Secret, Hex(c, "public", 768), salt, username, client.DerivePrivateKey(salt, username, code));
            await WriteJson(stream, timeout.Token, ("proof", session.Proof));
            using var proof = await ReadJson(stream, timeout.Token);
            client.VerifySession(ephemeral.Public, session, Hex(proof.RootElement, "proof", 64));
            byte[] key = SessionKey(session.Key);
            try
            {
                bool internet = Value(c, "internet") == "1" && InternetPeer.IsAddress(node.Internet?.Address);
                string localHost = ((IPEndPoint)tcp.Client.LocalEndPoint!).Address.ToString();
                var body = new PairRequest { DeviceId = caller, Credential = node.Credentials.LocalCredential,
                    Name = node.Catalog.DeviceName(caller),
                    PublicKey = DeviceIdentity.PublicKey(node.Credentials.LocalSigningKey),
                    MagicDns = internet ? InternetPeer.Host(caller) : localHost, Port = internet ? InternetPeer.Port : node.Port,
                    TailcatAddress = internet ? node.Internet!.Address : null };
                await WriteFrame(stream, Seal(JsonSerializer.SerializeToUtf8Bytes(body, JsonOptions.Value), key, username + ":request"), timeout.Token);
                byte[] response = Open(await ReadFrame(stream, timeout.Token), key, username + ":response");
                if (response.Length < 4 || BinaryPrimitives.ReadInt32BigEndian(response) != 200) throw new IOException("Pairing was not accepted. Show a new code and retry.");
                var peer = JsonSerializer.Deserialize(response.AsSpan(4), RetroJsonContext.Default.PairResponse);
                if (peer?.PublicKey is null || peer.PublicKey.Length > 0 && !DeviceIdentity.ValidPublicKey(peer.PublicKey)) throw new IOException("Invalid device public key.");
                if (peer is null || peer.DeviceId != device.DeviceId || peer.Credential is not { Length: >= 16 and <= 1024 } || peer.Port is < 1 or > 65535)
                    throw new IOException("The nearby device returned an invalid identity.");
                if (internet)
                {
                    if (peer.MagicDns != InternetPeer.Host(device.DeviceId) || !InternetPeer.IsAddress(peer.TailcatAddress) || peer.Port != InternetPeer.Port)
                        throw new IOException("The nearby device returned an invalid internet address.");
                    await node.Internet!.RememberPeerAsync(peer.DeviceId, peer.TailcatAddress!);
                }
                else if (peer.MagicDns != device.Host || peer.TailcatAddress is not null) throw new IOException("The nearby device's local address changed. Find it again.");
                await node.Credentials.RememberPeerAsync(peer.DeviceId, peer.Credential, timeout.Token);
                node.Catalog.UpsertPeer(peer.DeviceId, peer.MagicDns, peer.Port, "paired", internet ? null : localHost);
                node.Catalog.SaveDeviceName(peer.DeviceId, peer.Name.Length == 0 ? device.Name : peer.Name);
                if (peer.PublicKey.Length > 0) node.Catalog.SaveDevicePublicKey(peer.DeviceId, peer.PublicKey);
                node.ExplicitGroupPair(peer.DeviceId);
            }
            finally { CryptographicOperations.ZeroMemory(key); }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or CryptographicException or FormatException or JsonException or KeyNotFoundException)
        { throw new IOException("Pairing failed. Check the code and find the device again."); }
    }

    static string Value(JsonElement e, string key) => e.GetProperty(key).GetString() ?? throw new IOException("Invalid pairing message.");
    static string Hex(JsonElement e, string key, int max)
    { string value = Value(e, key); return value.Length is > 0 && value.Length <= max && value.All(char.IsAsciiHexDigit) ? value : throw new IOException("Invalid pairing proof."); }
    static byte[] SessionKey(string key) => HKDF.DeriveKey(HashAlgorithmName.SHA256, Convert.FromHexString(key), 32, info: "retrohub-lan-v1"u8.ToArray());
    internal static byte[] Seal(byte[] data, byte[] key, string context)
    {
        byte[] result = new byte[data.Length + 28]; RandomNumberGenerator.Fill(result.AsSpan(0, 12));
        using var aes = new AesGcm(key, 16); aes.Encrypt(result.AsSpan(0, 12), data, result.AsSpan(28), result.AsSpan(12, 16), Encoding.UTF8.GetBytes(context)); return result;
    }
    internal static byte[] Open(byte[] data, byte[] key, string context)
    {
        if (data.Length < 28) throw new IOException("Invalid pairing message."); byte[] result = new byte[data.Length - 28];
        using var aes = new AesGcm(key, 16); aes.Decrypt(data.AsSpan(0, 12), data.AsSpan(28), data.AsSpan(12, 16), result, Encoding.UTF8.GetBytes(context)); return result;
    }
    static async Task WriteJson(Stream stream, CancellationToken ct, params (string Key, string Value)[] values)
    {
        using var m = new MemoryStream(); using (var w = new Utf8JsonWriter(m)) { w.WriteStartObject(); foreach (var v in values) w.WriteString(v.Key, v.Value); w.WriteEndObject(); }
        await WriteFrame(stream, m.ToArray(), ct);
    }
    static async Task<JsonDocument> ReadJson(Stream stream, CancellationToken ct) => JsonDocument.Parse(await ReadFrame(stream, ct));
    static async Task WriteFrame(Stream stream, byte[] data, CancellationToken ct)
    { byte[] size = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(size, data.Length); await stream.WriteAsync(size, ct); await stream.WriteAsync(data, ct); }
    static async Task<byte[]> ReadFrame(Stream stream, CancellationToken ct)
    {
        byte[] size = new byte[4]; await stream.ReadExactlyAsync(size, ct); int length = BinaryPrimitives.ReadInt32BigEndian(size);
        if (length is < 1 or > 16384) throw new IOException("Invalid pairing message size."); byte[] data = new byte[length]; await stream.ReadExactlyAsync(data, ct); return data;
    }
    public async ValueTask DisposeAsync() { _stop.Cancel(); _listener.Stop(); await _loop; }
}
