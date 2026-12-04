using System.Runtime.InteropServices;

namespace RetroHub.Sync;

public interface ITailcatTransport
{
    string Address { get; }
    Task<Stream> ConnectAsync(string address, CancellationToken ct);
    Task<string?> PeerAddressAsync(string deviceId);
    Task RememberPeerAsync(string deviceId, string address);
}

public static class InternetPeer
{
    public const int Port = 8740;
    public static string Host(string deviceId) => deviceId + ".tailcat";
    public static bool IsHost(string host) => host.EndsWith(".tailcat", StringComparison.Ordinal)
        && Identifiers.IsId(host[..^8]);
    public static bool IsAddress(string? address) => address is { Length: >= 40 and <= 2048 }
        && address.StartsWith("tc", StringComparison.Ordinal)
        && address.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}

public sealed class TailcatTransport(Func<string, Task<string?>> readSecret, Func<string, string, Task> writeSecret,
    string? nativeDirectory = null) : ITailcatTransport, IAsyncDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate nint Call(nint json);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void Free(nint value);
    Call? _call; Free? _free;
    readonly SemaphoreSlim _lifecycle = new(1, 1);
    int _handle;
    public string Address { get; private set; } = "";
    public bool Ready => _handle != 0 && Address.Length != 0;

    JsonDocument Invoke(string op, params (string Key, object Value)[] fields)
    {
        if (_call is null)
        {
            string name = OperatingSystem.IsWindows() ? "retrohub_tailcat.dll" : OperatingSystem.IsAndroid() ? "libretrohub_tailcat.so" : "libretrohub_tailcat.dylib";
            nint module;
            try { module = NativeLibrary.Load(Path.Combine(nativeDirectory ?? AppContext.BaseDirectory, name)); }
            catch (DllNotFoundException) { throw new IOException("Internet sync is unavailable: this build is missing the Tailcat library."); }
            _call = Marshal.GetDelegateForFunctionPointer<Call>(NativeLibrary.GetExport(module, "rh_tailcat_call"));
            _free = Marshal.GetDelegateForFunctionPointer<Free>(NativeLibrary.GetExport(module, "rh_tailcat_free"));
        }
        using var memory = new MemoryStream();
        using (var w = new Utf8JsonWriter(memory))
        {
            w.WriteStartObject(); w.WriteString("op", op); w.WriteNumber("handle", _handle);
            foreach (var (key, value) in fields) { if (value is int i) w.WriteNumber(key, i); else w.WriteString(key, (string)value); }
            w.WriteEndObject();
        }
        nint input = Marshal.StringToCoTaskMemUTF8(Encoding.UTF8.GetString(memory.ToArray()));
        nint result = 0;
        try
        {
            result = _call(input);
            var doc = JsonDocument.Parse(Marshal.PtrToStringUTF8(result) ?? "{}");
            if (doc.RootElement.TryGetProperty("error", out var error))
            { string message = error.GetString() ?? "Internet sync failed."; doc.Dispose(); throw new IOException(message); }
            return doc;
        }
        finally { Marshal.FreeCoTaskMem(input); if (result != 0) _free!(result); }
    }

    public async Task StartAsync(string localHost, int localPort, CancellationToken ct = default)
    {
        await _lifecycle.WaitAsync(ct);
        try
        {
            if (Ready) return;
            if (_handle == 0)
            {
                string saved = await readSecret("identity") ?? "";
                using var created = await Task.Run(() => Invoke("create", ("state", saved)), ct);
                _handle = created.RootElement.GetProperty("handle").GetInt32();
                await writeSecret("identity", created.RootElement.GetProperty("state").GetString()!);
            }
            string interfaces = InterfaceSnapshot();
            using var started = await Task.Run(() => Invoke("start", ("target", $"{localHost}:{localPort}"), ("interfaces", interfaces)), ct);
            await writeSecret("identity", started.RootElement.GetProperty("state").GetString()!);
            Address = started.RootElement.GetProperty("address").GetString()!;
        }
        catch { await CloseCoreAsync(); throw; }
        finally { _lifecycle.Release(); }
    }

    public async Task<Stream> ConnectAsync(string address, CancellationToken ct)
    {
        if (!Ready) throw new IOException("Enable internet sync on this device first.");
        if (!InternetPeer.IsAddress(address)) throw new IOException("Invalid internet pairing address.");
        ct.ThrowIfCancellationRequested();
        // Native startup/dial each have a bounded timeout. Once submitted, consume
        // their result before cancellation so one-shot listeners can expire cleanly.
        string interfaces = InterfaceSnapshot();
        using var dialed = await Task.Run(() => Invoke("dial", ("address", address), ("interfaces", interfaces)));
        ct.ThrowIfCancellationRequested();
        var tcp = new TcpClient();
        try { await tcp.ConnectAsync(IPAddress.Loopback, dialed.RootElement.GetProperty("port").GetInt32(), ct); return tcp.GetStream(); }
        catch { tcp.Dispose(); throw; }
    }
    public Task<string?> PeerAddressAsync(string deviceId) => readSecret("peer-" + deviceId);
    static string InterfaceSnapshot()
    {
        if (!OperatingSystem.IsAndroid()) return "";
        using var memory = new MemoryStream();
        using (var w = new Utf8JsonWriter(memory))
        {
            w.WriteStartArray(); int index = 0;
            foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                w.WriteStartObject(); w.WriteString("name", nic.Name); w.WriteNumber("index", ++index);
                w.WriteBoolean("loopback", nic.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback);
                w.WriteStartArray("addresses");
                foreach (var u in nic.GetIPProperties().UnicastAddresses)
                {
                    if (u.Address.AddressFamily is not (AddressFamily.InterNetwork or AddressFamily.InterNetworkV6)) continue;
                    w.WriteStringValue(u.Address.ToString().Split('%')[0] + "/" + u.PrefixLength);
                }
                w.WriteEndArray(); w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        return Encoding.UTF8.GetString(memory.ToArray());
    }
    public Task RememberPeerAsync(string deviceId, string address)
    {
        if (!Identifiers.IsId(deviceId) || !InternetPeer.IsAddress(address)) throw new IOException("Invalid internet peer.");
        return writeSecret("peer-" + deviceId, address);
    }
    public async ValueTask DisposeAsync()
    {
        await _lifecycle.WaitAsync();
        try { await CloseCoreAsync(); } finally { _lifecycle.Release(); }
    }
    async Task CloseCoreAsync()
    {
        if (_handle != 0) { using var ignored = await Task.Run(() => Invoke("close")); }
        _handle = 0; Address = "";
    }
}
