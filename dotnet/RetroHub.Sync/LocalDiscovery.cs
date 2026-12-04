namespace RetroHub.Sync;

public sealed record NearbyDevice(string DeviceId, string Name, string Host, int PairingPort);

// One-hop discovery advertises only public metadata while the user has pairing open.
// Neither the code, credentials, nor Tailcat's secret address goes onto UDP.
public sealed class LocalDiscovery : IAsyncDisposable
{
    public const int Port = 8742;
    static readonly IPAddress Group = IPAddress.Parse("239.255.87.40");
    readonly UdpClient _udp;
    readonly CancellationTokenSource _stop = new();
    readonly Task _loop;
    public int ListeningPort => ((IPEndPoint)_udp.Client.LocalEndPoint!).Port;

    public LocalDiscovery(string deviceId, string name, Func<bool> visible, int pairingPort, int port = Port)
    {
        _udp = new UdpClient(AddressFamily.InterNetwork);
        _udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _udp.Client.Bind(new IPEndPoint(IPAddress.Any, port));
        foreach (var ip in LocalAddresses())
            try { _udp.JoinMulticastGroup(Group, ip); } catch (SocketException) { }
        _loop = Task.Run(async () =>
        {
            var last = DateTimeOffset.MinValue;
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    var packet = await _udp.ReceiveAsync(_stop.Token);
                    if (!visible() || packet.Buffer.Length > 512 || DateTimeOffset.UtcNow - last < TimeSpan.FromMilliseconds(100)) continue;
                    using var d = JsonDocument.Parse(packet.Buffer);
                    var root = d.RootElement;
                    if (root.GetProperty("protocol").GetString() != "retrohub-discovery-v1" || root.GetProperty("kind").GetString() != "find") continue;
                    string nonce = root.GetProperty("nonce").GetString() ?? "";
                    if (nonce.Length != 32 || !nonce.All(char.IsAsciiHexDigit)) continue;
                    var response = Encode("device", nonce, deviceId, name, pairingPort);
                    await _udp.SendAsync(response, packet.RemoteEndPoint, _stop.Token); last = DateTimeOffset.UtcNow;
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (SocketException) { if (_stop.IsCancellationRequested) break; }
            }
        });
    }

    internal static IReadOnlyList<IPAddress> LocalAddresses() => BindAddress.LocalUnicast()
        .Where(ip => !BindAddress.IsTailscale(ip) && !IPAddress.IsLoopback(ip)).Append(IPAddress.Loopback).Distinct().ToArray();

    internal static byte[] Encode(string kind, string nonce, string? id = null, string? name = null, int port = 0)
    {
        using var m = new MemoryStream();
        using (var w = new Utf8JsonWriter(m))
        {
            w.WriteStartObject(); w.WriteString("protocol", "retrohub-discovery-v1"); w.WriteString("kind", kind); w.WriteString("nonce", nonce);
            if (id is not null) { w.WriteString("device", id); w.WriteString("name", new string((name ?? "RetroHub").Where(c => !char.IsControl(c)).Take(60).ToArray())); w.WriteNumber("port", port); }
            w.WriteEndObject();
        }
        return m.ToArray();
    }

    internal static NearbyDevice? Decode(byte[] bytes, IPEndPoint sender, string nonce, string ownId)
    {
        if (bytes.Length > 1024) return null;
        try
        {
            using var d = JsonDocument.Parse(bytes); var r = d.RootElement;
            if (r.GetProperty("protocol").GetString() != "retrohub-discovery-v1" || r.GetProperty("kind").GetString() != "device" || r.GetProperty("nonce").GetString() != nonce) return null;
            string id = r.GetProperty("device").GetString() ?? "", name = r.GetProperty("name").GetString() ?? "";
            int port = r.GetProperty("port").GetInt32();
            if (!Identifiers.IsId(id) || id == ownId || name.Length is < 1 or > 60 || name.Any(char.IsControl) || port is < 1 or > 65535) return null;
            return new(id, name, sender.Address.ToString(), port);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { return null; }
    }

    public static async Task<IReadOnlyList<NearbyDevice>> FindAsync(string ownId, CancellationToken ct = default,
        TimeSpan? duration = null, int port = Port, IPEndPoint? testDestination = null)
    {
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
        udp.EnableBroadcast = true; udp.MulticastLoopback = true; udp.Ttl = 1;
        string nonce = Guid.NewGuid().ToString("N"); byte[] query = Encode("find", nonce);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(duration ?? TimeSpan.FromSeconds(4));
        var found = new Dictionary<string, NearbyDevice>();
        for (int attempt = 0; attempt < 3 && !timeout.IsCancellationRequested; attempt++)
        {
            if (testDestination is not null) await udp.SendAsync(query, testDestination, ct);
            else
            {
                foreach (var address in LocalAddresses())
                {
                    try { udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, address.GetAddressBytes()); await udp.SendAsync(query, new IPEndPoint(Group, port), ct); }
                    catch (SocketException) { }
                }
                try { await udp.SendAsync(query, new IPEndPoint(IPAddress.Broadcast, port), ct); } catch (SocketException) { }
            }
            using var round = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token); round.CancelAfter(TimeSpan.FromMilliseconds(1300));
            try
            {
                while (true)
                {
                    var packet = await udp.ReceiveAsync(round.Token); var device = Decode(packet.Buffer, packet.RemoteEndPoint, nonce, ownId);
                    if (device is not null && found.Count < 64) found[device.DeviceId] = device;
                }
            }
            catch (OperationCanceledException) { }
        }
        ct.ThrowIfCancellationRequested(); return found.Values.OrderBy(d => d.Name).ToArray();
    }

    public async ValueTask DisposeAsync()
    { _stop.Cancel(); _udp.Dispose(); await _loop; _stop.Dispose(); }
}
